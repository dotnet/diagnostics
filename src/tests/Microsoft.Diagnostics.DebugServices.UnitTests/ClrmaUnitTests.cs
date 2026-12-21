// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using Microsoft.Diagnostics.Clrma;
using Microsoft.Diagnostics.Clrma.Commands;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Xunit;

namespace Microsoft.Diagnostics.DebugServices.UnitTests;

public class ClrmaUnitTests
{
    private const int S_OK = HResult.S_OK;
    private const int S_FALSE = HResult.S_FALSE;
    private const int E_FAIL = HResult.E_FAIL;
    private const int E_INVALIDARG = HResult.E_INVALIDARG;
    private const int E_NOINTERFACE = HResult.E_NOINTERFACE;
    private const int E_NOTIMPL = HResult.E_NOTIMPL;
    private const int E_BOUNDS = unchecked((int)0x8000000B);

    [Fact]
    public void ClrmaConfigCommandTogglesFlagsAndScheme()
    {
        ServiceContainer services = new(null);
        CaptureConsoleService console = new();
        ClrmaConfiguration config = new();
        services.AddService<IConsoleService>(console);
        services.AddService(config);

        CommandService commands = new();
        commands.AddCommands<ClrmaConfigCommand>();

        commands.Execute("clrmaconfig -disable -dac -managed -enumScheme 1", services);
        Assert.False(config.DacClrmaEnabled);
        Assert.False(config.CrashInfoClrmaEnabled);
        Assert.Equal(ModuleEnumerationScheme.EntryPointModule, config.ModuleEnumerationScheme);
        Assert.Contains(console.OutputLines, line => line.Contains("CLRMA direct DAC support:") && line.Contains("disabled"));
        Assert.Contains(console.OutputLines, line => line.Contains("CLRMA crashinfo support:") && line.Contains("disabled"));
        Assert.Contains(console.OutputLines, line => line.Contains("-enumScheme 1"));

        console.OutputLines.Clear();
        commands.Execute("clrmaconfig -enable -dac -managed -enumScheme 3", services);
        Assert.True(config.DacClrmaEnabled);
        Assert.True(config.CrashInfoClrmaEnabled);
        Assert.Equal(ModuleEnumerationScheme.All, config.ModuleEnumerationScheme);
        Assert.Contains(console.OutputLines, line => line.Contains("CLRMA direct DAC support:") && line.Contains("enabled"));
        Assert.Contains(console.OutputLines, line => line.Contains("CLRMA crashinfo support:") && line.Contains("enabled"));
        Assert.Contains(console.OutputLines, line => line.Contains("-enumScheme 3"));

        commands.Execute("clrmaconfig -enumScheme 0", services);
        Assert.Equal(ModuleEnumerationScheme.None, config.ModuleEnumerationScheme);

        commands.Execute("clrmaconfig -enumScheme 2", services);
        Assert.Equal(ModuleEnumerationScheme.EntryPointAndEntryPointDllModule, config.ModuleEnumerationScheme);
    }

    [Fact]
    public void ClrmaManagedAnalysisRequiresTargetAndAssociation()
    {
        Host host = new(HostType.DotnetDump);
        host.ServiceManager.RegisterModule(new ClrmaModule());
        host.CreateServiceContainer();

        ICLRManagedAnalysis analysis = new ClrmaManagedAnalysis(host);
        Assert.Equal(S_OK, analysis.GetProviderName(out string? providerName));
        Assert.Equal("SOSCLRMA", providerName);

        Assert.Equal(E_FAIL, analysis.GetThread(0, out _));
        Assert.Equal(E_FAIL, analysis.GetException(0x1000, out _));
        Assert.Equal(E_FAIL, analysis.GetObjectInspection(out _));
        Assert.Equal(E_NOINTERFACE, analysis.AssociateClient(0));
    }

    [Fact]
    public void ClrmaManagedAnalysisInvokesFlushCheckOnAssociateClient()
    {
        Host host = new(HostType.DbgEng);
        host.ServiceManager.RegisterModule(new ClrmaModule());
        ServiceContainer globalServices = host.CreateServiceContainer();
        FakeNativeDebugger nativeDebugger = new();
        globalServices.AddService<Microsoft.Diagnostics.DebugServices.ISOSModule>(nativeDebugger);

        ICLRManagedAnalysis analysis = new ClrmaManagedAnalysis(host);
        Assert.Equal(E_NOINTERFACE, analysis.AssociateClient(0));
        Assert.Equal(1, nativeDebugger.FlushCheckCalls);
        Assert.Equal(E_NOINTERFACE, analysis.AssociateClient(0));
        Assert.Equal(2, nativeDebugger.FlushCheckCalls);
    }

    private sealed class FakeNativeDebugger : Microsoft.Diagnostics.DebugServices.ISOSModule
    {
        public int FlushCheckCalls { get; private set; }
        public string SOSPath => string.Empty;
        public void FlushCheck() => FlushCheckCalls++;
    }

    [Fact]
    public void ClrmaManagedAnalysisRespectsConfigurationAndModuleScheme()
    {
        Host host = new(HostType.DotnetDump);
        host.ServiceManager.RegisterModule(new ClrmaModule());
        ServiceContainer globalServices = host.CreateServiceContainer();
        ContextService context = new(host);
        globalServices.AddService<IContextService>(context);

        ClrmaConfiguration config = globalServices.GetRequiredService<ClrmaConfiguration>();
        config.DacClrmaEnabled = false;
        config.ModuleEnumerationScheme = ModuleEnumerationScheme.All;

        FakeCrashInfoService crashInfo = new(threadId: 42);
        FakeCrashInfoModuleService moduleService = new(crashInfo);

        TestTarget target = new(host, factory =>
        {
            factory.AddServiceFactory<ICrashInfoModuleService>(_ => moduleService);
            factory.AddServiceFactory<IThreadService>(_ => new FakeThreadService(new FakeThread(42)));
        });
        context.SetCurrentTarget(target);

        ICLRManagedAnalysis analysis = new ClrmaManagedAnalysis(host);

        config.CrashInfoClrmaEnabled = false;
        Assert.Equal(E_NOINTERFACE, analysis.AssociateClient(0));
        Assert.Null(moduleService.LastScheme);

        config.CrashInfoClrmaEnabled = true;
        Assert.Equal(S_OK, analysis.AssociateClient(0));
        Assert.Equal(ModuleEnumerationScheme.All, moduleService.LastScheme);
        Assert.Equal(S_OK, analysis.GetThread(42, out ICLRMAClrThread? thread));
        Assert.NotNull(thread);
        Assert.Equal(S_OK, thread!.GetOSThreadId(out uint osTid));
        Assert.Equal(42u, osTid);
        Assert.Equal(E_NOTIMPL, analysis.GetObjectInspection(out _));

        target.Destroy();
        globalServices.DisposeServices();
    }

    [Theory]
    [InlineData(RuntimeType.NativeAOT, false)]
    [InlineData(RuntimeType.NetCore, true)]
    public void ClrmaManagedAnalysisSkipsDacProviderForNativeAot(RuntimeType runtimeType, bool expectDacProvider)
    {
        Host host = new(HostType.DotnetDump);
        host.ServiceManager.RegisterModule(new ClrmaModule());
        ServiceContainer globalServices = host.CreateServiceContainer();
        ContextService context = new(host);
        globalServices.AddService<IContextService>(context);

        FakeRuntime runtime = new(runtimeType);
        TestTarget target = new(host, factory =>
        {
            factory.AddServiceFactory<ICrashInfoModuleService>(_ => new FakeCrashInfoModuleService(null));
            factory.RemoveServiceFactory<IRuntimeService>();
            factory.AddServiceFactory<IRuntimeService>(_ => new FakeRuntimeService(runtime));
        });
        context.SetCurrentTarget(target);

        ICLRManagedAnalysis analysis = new ClrmaManagedAnalysis(host);
        Assert.Equal(E_NOINTERFACE, analysis.AssociateClient(0));
        Assert.Equal(expectDacProvider, runtime.RecordingServices.Requested.Contains(typeof(RuntimeWrapper)));

        target.Destroy();
        globalServices.DisposeServices();
    }

    [Fact]
    public void CrashInfoProviderResolvesThreadsExceptionsAndFrames()
    {
        Host host = new(HostType.DotnetDump);
        ServiceContainer globalServices = host.CreateServiceContainer();
        ContextService context = new(host);
        globalServices.AddService<IContextService>(context);

        FakeException inner = new(
            address: 0x2000,
            type: "System.FormatException",
            message: "bad format",
            hresult: 0x80131537,
            frames: [new FakeStackFrame(0x5000, 0x6000, 0x4000, null, null, 0)]);
        FakeException outer = new(
            address: 0x1000,
            type: "System.InvalidOperationException",
            message: "outer failure",
            hresult: 0x80131509,
            frames: [new FakeStackFrame(0x3010, 0x7000, 0x3000, "MyApp", "Program.Main", 0x10)],
            innerExceptions: [inner]);
        FakeException nested = new(
            address: 0x3000,
            type: "System.Exception",
            message: "nested",
            hresult: 0x80131500,
            frames: []);

        FakeCrashInfoService crashInfo = new(threadId: 99);
        crashInfo.ThreadExceptions[99] = outer;
        crashInfo.NestedExceptions[99] = [nested];
        crashInfo.ExceptionsByAddress[outer.Address] = outer;

        FakeThread currentThread = new(7);
        FakeThread crashThread = new(99);
        FakeThread eventThread = new(123);

        FakeLastEventDebugControl? debugControl = null;
        FakeDebugSystemObjects? debugSystem = null;
        TestTarget target = new(host, factory =>
        {
            factory.AddServiceFactory<ICrashInfoService>(_ => crashInfo);
            factory.AddServiceFactory<IThreadService>(_ => new FakeThreadService(currentThread, crashThread, eventThread));
            factory.AddServiceFactory<INativeDebugControl>(_ => debugControl!);
            factory.AddServiceFactory<INativeDebugSystemObjects>(_ => debugSystem!);
        });
        context.SetCurrentTarget(target);
        context.SetCurrentThread(currentThread.ThreadId);

        ICLRManagedAnalysis provider = new ClrmaManagedAnalysis(host);
        Assert.Equal(S_OK, provider.GetProviderName(out string? name));
        Assert.Equal("SOSCLRMA", name);
        Assert.Equal(S_OK, provider.AssociateClient(0));

        // 0 resolves current thread; uint.MaxValue without DbgEng resolves crashInfo.ThreadId.
        Assert.Equal(S_OK, provider.GetThread(0, out ICLRMAClrThread? current));
        Assert.Equal(S_OK, current!.GetOSThreadId(out uint currentTid));
        Assert.Equal(7u, currentTid);

        Assert.Equal(S_OK, provider.GetThread(uint.MaxValue, out ICLRMAClrThread? lastEvent));
        Assert.Equal(S_OK, lastEvent!.GetOSThreadId(out uint crashTid));
        Assert.Equal(99u, crashTid);
        Assert.Equal(E_INVALIDARG, provider.GetThread(999, out _));

        // Verify thread methods.
        Assert.Equal(S_FALSE, lastEvent.GetDebuggerCommand(out string? threadCmd));
        Assert.Null(threadCmd);
        Assert.Equal(E_NOTIMPL, lastEvent.GetFrameCount(out _));
        Assert.Equal(E_NOTIMPL, lastEvent.Frame(0, out _, out _, out _, out _, out _));

        Assert.Equal(S_OK, lastEvent.GetCurrentException(out ICLRMAClrException? ex));
        Assert.NotNull(ex);
        Assert.Equal(S_FALSE, ex!.GetDebuggerCommand(out string? exCmd));
        Assert.Null(exCmd);
        Assert.Equal(S_OK, ex.GetAddress(out ulong addr));
        Assert.Equal(0x1000ul, addr);
        Assert.Equal(S_OK, ex.GetHResult(out int hr));
        Assert.Equal(unchecked((int)0x80131509), hr);
        Assert.Equal(S_OK, ex.GetType(out string? exType));
        Assert.Equal("System.InvalidOperationException", exType);
        Assert.Equal(S_OK, ex.GetMessage(out string? exMsg));
        Assert.Equal("outer failure", exMsg);

        Assert.Equal(S_OK, ex.GetFrameCount(out uint frameCount));
        Assert.Equal(1u, frameCount);
        Assert.Equal(S_OK, ex.Frame(0, out ulong ip, out ulong sp, out string? mod, out string? fn, out ulong disp));
        Assert.Equal(0x3010ul, ip);
        Assert.Equal(0x7000ul, sp);
        Assert.Equal("MyApp", mod);
        Assert.Equal("Program.Main", fn);
        Assert.Equal(0x10ul, disp);
        Assert.Equal(E_BOUNDS, ex.Frame(1, out _, out _, out _, out _, out _));

        Assert.Equal(S_OK, ex.GetInnerExceptionCount(out ushort innerCount));
        Assert.Equal((ushort)1, innerCount);
        Assert.Equal(S_OK, ex.InnerException(0, out ICLRMAClrException? innerEx));
        Assert.Equal(E_BOUNDS, ex.InnerException(1, out _));
        Assert.Equal(S_OK, innerEx!.Frame(0, out _, out _, out string? fallbackMod, out string? fallbackFn, out _));
        Assert.Equal("module_0000000000004000", fallbackMod);
        Assert.Equal("function_0000000000005000", fallbackFn);

        Assert.Equal(S_OK, lastEvent.GetNestedExceptionCount(out ushort nestedCount));
        Assert.Equal((ushort)1, nestedCount);
        Assert.Equal(S_OK, lastEvent.NestedException(0, out ICLRMAClrException? nestedEx));
        Assert.Equal(S_OK, nestedEx!.GetType(out string? nestedType));
        Assert.Equal("System.Exception", nestedType);
        Assert.Equal(E_BOUNDS, lastEvent.NestedException(1, out _));

        Assert.Equal(S_OK, provider.GetException(0x1000, out _));
        Assert.Equal(E_INVALIDARG, provider.GetException(0xDEAD, out _));

        // When DbgEng services are available, uint.MaxValue uses GetLastEventInformation + GetThreadIdsByIndex.
        debugControl = new FakeLastEventDebugControl(eventThreadIndex: 3);
        debugSystem = new FakeDebugSystemObjects(expectedIndex: 3, osThreadId: 123);
        TestTarget dbgEngTarget = new(host, factory =>
        {
            factory.AddServiceFactory<ICrashInfoService>(_ => crashInfo);
            factory.AddServiceFactory<IThreadService>(_ => new FakeThreadService(currentThread, crashThread, eventThread));
            factory.AddServiceFactory<INativeDebugControl>(_ => debugControl);
            factory.AddServiceFactory<INativeDebugSystemObjects>(_ => debugSystem);
        });
        context.SetCurrentTarget(dbgEngTarget);
        ICLRManagedAnalysis dbgEngProvider = new ClrmaManagedAnalysis(host);
        Assert.Equal(S_OK, dbgEngProvider.AssociateClient(0));
        Assert.Equal(S_OK, dbgEngProvider.GetThread(uint.MaxValue, out ICLRMAClrThread? dbgEngLastEvent));
        Assert.Equal(S_OK, dbgEngLastEvent!.GetOSThreadId(out uint dbgEngTid));
        Assert.Equal(123u, dbgEngTid);

        dbgEngTarget.Destroy();
        target.Destroy();
        globalServices.DisposeServices();
    }

    private sealed class CaptureConsoleService : IConsoleService
    {
        public List<string> OutputLines { get; } = [];
        public void Write(string value) => OutputLines.Add(value);
        public void WriteWarning(string value) => OutputLines.Add(value);
        public void WriteError(string value) => OutputLines.Add(value);
        public void WriteDml(string value) => OutputLines.Add(value);
        public void WriteDmlExec(string text, string action) => OutputLines.Add(text);
        public void WriteString(OutputType type, OutputLevel level, string value) => OutputLines.Add(value);
        public System.Threading.CancellationToken CancellationToken { get; set; }
        public int WindowWidth => 80;
        public bool SupportsDml => false;
    }

    private sealed class TestTarget : Target
    {
        public TestTarget(Host host, Action<ServiceContainerFactory>? configure = null)
            : base(host, null)
        {
            OperatingSystem = System.Runtime.InteropServices.OSPlatform.Windows;
            Architecture = System.Runtime.InteropServices.Architecture.X64;
            ProcessId = 1234;
            configure?.Invoke(_serviceContainerFactory);
            Finished();
        }
    }

    private sealed class FakeCrashInfoModuleService(ICrashInfoService? service) : ICrashInfoModuleService
    {
        public ModuleEnumerationScheme? LastScheme { get; private set; }

        public ICrashInfoService? Create(ModuleEnumerationScheme scheme)
        {
            LastScheme = scheme;
            return service;
        }
    }

    private sealed class RecordingServiceProvider : IServiceProvider
    {
        public List<Type> Requested { get; } = [];

        public object? GetService(Type serviceType)
        {
            Requested.Add(serviceType);
            return null;
        }
    }

    private sealed class FakeRuntime(RuntimeType runtimeType) : IRuntime
    {
        public RecordingServiceProvider RecordingServices { get; } = new();
        public int Id => 0;
        public ITarget Target => throw new NotSupportedException();
        public IServiceProvider Services => RecordingServices;
        public RuntimeType RuntimeType => runtimeType;
        public Version RuntimeVersion => new(10, 0);
        public IModule RuntimeModule => throw new NotSupportedException();
        public string RuntimeModuleDirectory { get; set; } = string.Empty;
        public string GetDacFilePath(out bool verifySignature) => throw new NotSupportedException();
        public int GetClrDataProcessFromCDac(out IntPtr clrDataProcess) => throw new NotSupportedException();
        public string GetDbiFilePath() => throw new NotSupportedException();
    }

    private sealed class FakeRuntimeService(IRuntime runtime) : IRuntimeService
    {
        public ulong? PreferredRuntimeModule { get; set; }
        public IEnumerable<IRuntime> EnumerateRuntimes(RuntimeEnumerationFlags flags = RuntimeEnumerationFlags.Default) => [runtime];
    }

    private sealed class FakeCrashInfoService(uint threadId) : ICrashInfoService
    {
        public uint ThreadId { get; } = threadId;
        public uint HResult => 0;
        public CrashReason CrashReason => CrashReason.Unknown;
        public RuntimeType RuntimeType => RuntimeType.SingleFile;
        public ulong RuntimeBaseAddress => 0;
        public string RuntimeVersion => "10.0.0";
        public string Message => string.Empty;
        public Dictionary<uint, IException> ThreadExceptions { get; } = [];
        public Dictionary<uint, IEnumerable<IException>> NestedExceptions { get; } = [];
        public Dictionary<ulong, IException> ExceptionsByAddress { get; } = [];

        public IException? GetThreadException(uint threadId) => ThreadExceptions.TryGetValue(threadId, out IException? ex) ? ex : null;
        public IEnumerable<IException> GetNestedExceptions(uint threadId) => NestedExceptions.TryGetValue(threadId, out IEnumerable<IException>? list) ? list : [];
        public IException? GetException(ulong address) => ExceptionsByAddress.TryGetValue(address, out IException? ex) ? ex : null;
    }

    private sealed class FakeException(ulong address, string type, string message, uint hresult, IStackFrame[] frames, IException[]? innerExceptions = null) : IException
    {
        public ulong Address => address;
        public string Type => type;
        public string Message => message;
        public uint HResult => hresult;
        public IStack Stack { get; } = new FakeStack(frames);
        public IEnumerable<IException> InnerExceptions => innerExceptions ?? [];
    }

    private sealed class FakeStack(IStackFrame[] frames) : IStack
    {
        public int FrameCount => frames.Length;
        public IStackFrame GetStackFrame(int index) =>
            (uint)index < (uint)frames.Length ? frames[index] : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private sealed class FakeStackFrame(ulong ip, ulong sp, ulong moduleBase, string? moduleName, string? functionName, ulong displacement) : IStackFrame
    {
        public ulong InstructionPointer => ip;
        public ulong StackPointer => sp;
        public ulong ModuleBase => moduleBase;

        public void GetMethodName(out string? moduleNameOut, out string? methodNameOut, out ulong displacementOut)
        {
            moduleNameOut = moduleName;
            methodNameOut = functionName;
            displacementOut = displacement;
        }
    }

    private sealed class FakeThread(uint threadId) : IThread
    {
        public ITarget Target => throw new NotImplementedException();
        public IServiceProvider Services => throw new NotImplementedException();
        public int ThreadIndex => 0;
        public uint ThreadId => threadId;
        public ReadOnlySpan<byte> GetThreadContext() => ReadOnlySpan<byte>.Empty;
        public bool TryGetRegisterValue(int registerIndex, out ulong value) { value = 0; return false; }
        public ulong GetThreadTeb() => 0;
    }

    private sealed class FakeThreadService(params FakeThread[] threads) : IThreadService
    {
        public IEnumerable<RegisterInfo> Registers => [];
        public int InstructionPointerIndex => 0;
        public int FramePointerIndex => 0;
        public int StackPointerIndex => 0;
        public bool TryGetRegisterIndexByName(string name, out int registerIndex) { registerIndex = 0; return false; }
        public bool TryGetRegisterInfo(int registerIndex, out RegisterInfo info) { info = default; return false; }
        public IEnumerable<IThread> EnumerateThreads() => threads;
        public IThread GetThreadFromIndex(int threadIndex) => threads[threadIndex];
        public IThread GetThreadFromId(uint threadId)
        {
            foreach (FakeThread thread in threads)
            {
                if (thread.ThreadId == threadId)
                {
                    return thread;
                }
            }
            throw new DiagnosticsException($"Thread {threadId} not found");
        }
    }

    private sealed unsafe class FakeLastEventDebugControl(uint eventThreadIndex) : INativeDebugControl
    {
        public int GetLastEventInformation(out DEBUG_EVENT type, out uint processId, out uint threadId, void* extraInformation, uint extraInformationSize, uint* extraInformationUsed, byte* description, uint descriptionSize, uint* descriptionUsed)
        {
            type = (DEBUG_EVENT)1;
            processId = 1234;
            threadId = eventThreadIndex;
            return S_OK;
        }

        public int Reserved03() => throw new NotImplementedException();
        public int Reserved04() => throw new NotImplementedException();
        public int Reserved05() => throw new NotImplementedException();
        public int Reserved06() => throw new NotImplementedException();
        public int Reserved07() => throw new NotImplementedException();
        public int Reserved08() => throw new NotImplementedException();
        public int Reserved09() => throw new NotImplementedException();
        public int Reserved10() => throw new NotImplementedException();
        public int Reserved11() => throw new NotImplementedException();
        public int Reserved12() => throw new NotImplementedException();
        public int Reserved13() => throw new NotImplementedException();
        public int Reserved14() => throw new NotImplementedException();
        public int OutputVaList(DEBUG_OUTPUT mask, byte* format, IntPtr args) => throw new NotImplementedException();
        public int Reserved16() => throw new NotImplementedException();
        public int ControlledOutputVaList(DEBUG_OUTCTL outputControl, DEBUG_OUTPUT mask, byte* format, IntPtr args) => throw new NotImplementedException();
        public int Reserved18() => throw new NotImplementedException();
        public int Reserved19() => throw new NotImplementedException();
        public int Reserved20() => throw new NotImplementedException();
        public int Reserved21() => throw new NotImplementedException();
        public int Reserved22() => throw new NotImplementedException();
        public int Reserved23() => throw new NotImplementedException();
        public int Reserved24() => throw new NotImplementedException();
        public int Reserved25() => throw new NotImplementedException();
        public int Disassemble(ulong offset, DEBUG_DISASM flags, IntPtr buffer, uint bufferSize, out uint size, out ulong endOffset) => throw new NotImplementedException();
        public int Reserved27() => throw new NotImplementedException();
        public int Reserved28() => throw new NotImplementedException();
        public int Reserved29() => throw new NotImplementedException();
        public int Reserved30() => throw new NotImplementedException();
        public int GetStackTrace(ulong frameOffset, ulong stackOffset, ulong instructionOffset, DEBUG_STACK_FRAME* frames, uint framesSize, uint* framesFilled) => throw new NotImplementedException();
        public int Reserved32() => throw new NotImplementedException();
        public int Reserved33() => throw new NotImplementedException();
        public int GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier) => throw new NotImplementedException();
        public int Reserved35() => throw new NotImplementedException();
        public int GetExecutingProcessorType(out IMAGE_FILE_MACHINE type) => throw new NotImplementedException();
        public int Reserved37() => throw new NotImplementedException();
        public int Reserved38() => throw new NotImplementedException();
        public int Reserved39() => throw new NotImplementedException();
        public unsafe int GetSystemVersion(out uint platformId, out uint major, out uint minor, byte* servicePackString, int servicePackStringSize, uint* servicePackStringUsed, out uint servicePackNumber, byte* buildString, int buildStringSize, uint* buildStringUsed) => throw new NotImplementedException();
        public int GetPageSize(out uint size) => throw new NotImplementedException();
        public int Reserved42() => throw new NotImplementedException();
        public int Reserved43() => throw new NotImplementedException();
        public int Reserved44() => throw new NotImplementedException();
        public int Reserved45() => throw new NotImplementedException();
        public int Reserved46() => throw new NotImplementedException();
        public int GetEffectiveProcessorType(out IMAGE_FILE_MACHINE type) => throw new NotImplementedException();
        public int Reserved48() => throw new NotImplementedException();
        public int GetExecutionStatus(out DEBUG_STATUS status) => throw new NotImplementedException();
        public int SetExecutionStatus(DEBUG_STATUS status) => throw new NotImplementedException();
        public int Reserved51() => throw new NotImplementedException();
        public int Reserved52() => throw new NotImplementedException();
        public int GetEngineOptions(out DEBUG_ENGOPT options) => throw new NotImplementedException();
        public int Reserved54() => throw new NotImplementedException();
        public int Reserved55() => throw new NotImplementedException();
        public int Reserved56() => throw new NotImplementedException();
        public int Reserved57() => throw new NotImplementedException();
        public int Reserved58() => throw new NotImplementedException();
        public int Reserved59() => throw new NotImplementedException();
        public int Reserved60() => throw new NotImplementedException();
        public int Reserved61() => throw new NotImplementedException();
        public int Reserved62() => throw new NotImplementedException();
        public int Evaluate(byte* expression, DEBUG_VALUE_TYPE desiredType, out DEBUG_VALUE value, out uint remainderIndex) => throw new NotImplementedException();
        public int Reserved64() => throw new NotImplementedException();
        public int Reserved65() => throw new NotImplementedException();
        public int Execute(DEBUG_OUTCTL outputControl, byte* command, DEBUG_EXECUTE flags) => throw new NotImplementedException();
        public int Reserved66() => throw new NotImplementedException();
        public int Reserved67() => throw new NotImplementedException();
        public int Reserved68() => throw new NotImplementedException();
        public int Reserved69() => throw new NotImplementedException();
        public int Reserved70() => throw new NotImplementedException();
        public int Reserved71() => throw new NotImplementedException();
        public int Reserved72() => throw new NotImplementedException();
        public int Reserved73() => throw new NotImplementedException();
        public int Reserved74() => throw new NotImplementedException();
        public int Reserved75() => throw new NotImplementedException();
        public int Reserved76() => throw new NotImplementedException();
        public int Reserved77() => throw new NotImplementedException();
        public int Reserved78() => throw new NotImplementedException();
        public int Reserved79() => throw new NotImplementedException();
        public int Reserved80() => throw new NotImplementedException();
        public int GetNumberEventFilters(out uint specificEvents, out uint specificExceptions, out uint arbitraryExceptions) => throw new NotImplementedException();
        public int Reserved82() => throw new NotImplementedException();
        public int GetEventFilterCommand(uint index, byte* buffer, int bufferSize, out uint commandSize) => throw new NotImplementedException();
        public int SetEventFilterCommand(uint index, byte* command) => throw new NotImplementedException();
        public int Reserved85() => throw new NotImplementedException();
        public int Reserved86() => throw new NotImplementedException();
        public int Reserved87() => throw new NotImplementedException();
        public int Reserved88() => throw new NotImplementedException();
        public int GetExceptionFilterParameters(uint count, uint* codes, uint start, DEBUG_EXCEPTION_FILTER_PARAMETERS* parameters) => throw new NotImplementedException();
        public int SetExceptionFilterParameters(uint count, DEBUG_EXCEPTION_FILTER_PARAMETERS* parameters) => throw new NotImplementedException();
        public int Reserved91() => throw new NotImplementedException();
        public int Reserved92() => throw new NotImplementedException();
        public int WaitForEvent(DEBUG_WAIT flags, uint timeout) => throw new NotImplementedException();
    }

    private sealed unsafe class FakeDebugSystemObjects(uint expectedIndex, uint osThreadId) : INativeDebugSystemObjects
    {
        public int GetThreadIdsByIndex(uint start, uint count, uint* ids, uint* sysIds)
        {
            if (start != expectedIndex || count != 1)
            {
                return E_INVALIDARG;
            }
            if (ids != null)
            {
                *ids = start;
            }
            if (sysIds != null)
            {
                *sysIds = osThreadId;
            }
            return S_OK;
        }

        public int Reserved03() => throw new NotImplementedException();
        public int Reserved04() => throw new NotImplementedException();
        public int GetCurrentThreadId(out uint id) => throw new NotImplementedException();
        public int SetCurrentThreadId(uint id) => throw new NotImplementedException();
        public int Reserved07() => throw new NotImplementedException();
        public int Reserved08() => throw new NotImplementedException();
        public int GetNumberThreads(out uint number) => throw new NotImplementedException();
        public int Reserved10() => throw new NotImplementedException();
        public int Reserved12() => throw new NotImplementedException();
        public int Reserved13() => throw new NotImplementedException();
        public int Reserved14() => throw new NotImplementedException();
        public int GetCurrentThreadTeb(out ulong offset) => throw new NotImplementedException();
        public int Reserved16() => throw new NotImplementedException();
        public int GetCurrentThreadSystemId(out uint sysId) => throw new NotImplementedException();
        public int GetThreadIdBySystemId(uint sysId, out uint id) => throw new NotImplementedException();
        public int Reserved19() => throw new NotImplementedException();
        public int Reserved20() => throw new NotImplementedException();
        public int Reserved21() => throw new NotImplementedException();
        public int Reserved22() => throw new NotImplementedException();
        public int Reserved23() => throw new NotImplementedException();
        public int Reserved24() => throw new NotImplementedException();
        public int Reserved25() => throw new NotImplementedException();
        public int Reserved26() => throw new NotImplementedException();
        public int GetCurrentProcessSystemId(out uint sysId) => throw new NotImplementedException();
        public int Reserved28() => throw new NotImplementedException();
        public int GetCurrentProcessHandle(out ulong handle) => throw new NotImplementedException();
    }
}
