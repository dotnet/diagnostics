// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.ExtensionCommands;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Xunit;
using DbgEngExceptionRecord = Microsoft.Diagnostics.DebugServices.Interop.DbgEng.EXCEPTION_RECORD64;

namespace Microsoft.Diagnostics.DebugServices.UnitTests;

public sealed partial class ClrNotificationTests
{
    [Theory]
    [InlineData(HostType.DbgEng)]
    [InlineData(HostType.Lldb)]
    public static void ManagedNotificationCallbackControlsStop(HostType hostType)
    {
        (ServiceContainer target, _, TestClrNotificationService notifications, _, _) =
            CreateTestTarget(hostType);

        TestNotificationHandler handler = new(stopOnModuleLoad: false);
        notifications.SetHandler("test", handler);
        Assert.True(notifications.HasHandler("test"));
        Assert.False(notifications.RaiseModuleLoaded());
        Assert.Equal(1, handler.ModuleLoadCount);

        Assert.True(notifications.RemoveHandler("test"));
        Assert.False(notifications.HasHandler("test"));

        notifications.SetHandler("test", new TestNotificationHandler(stopOnModuleLoad: true));
        Assert.True(notifications.RaiseModuleLoaded());
        target.DisposeServices();
        Assert.False(notifications.HasHandler("test"));
    }

    [Fact]
    public static void NotificationFlagsRefCountAndDisableWhenUnused()
    {
        Host host = new(HostType.DbgEng);
        host.CreateServiceContainer();
        ContextService context = new(host);
        FakeClrDataProcess process = new();
        using TestNotificationServiceBase service = new(context, process);

        TestNotificationHandler modHandler = new(stopOnModuleLoad: false);
        TestNotificationHandler catchHandler = new(stopOnModuleLoad: false);
        TestNotificationHandler gcHandler = new(stopOnModuleLoad: false);

        service.SetHandler("bpmd", modHandler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD);
        Assert.Equal(1, service.StartCount);
        Assert.Equal(
            CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD,
            process.Flags);
        Assert.Equal(0, process.SetGcNotificationCallCount);

        service.SetHandler(
            "stoponcatch",
            catchHandler,
            CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD,
            ClrGcNotificationGeneration.Gen0);
        Assert.Equal(
            CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER,
            process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.Gen0, process.GcGenerations);

        // Updating "bpmd" to drop MODULE_LOAD keeps MODULE_LOAD enabled because "stoponcatch" still needs it.
        int otherCallsBeforeNoOp = process.SetOtherNotificationFlagsCallCount;
        int gcCallsBeforeNoOp = process.SetGcNotificationCallCount;
        service.SetHandler("bpmd", modHandler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD);
        Assert.Equal(
            CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD | CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER,
            process.Flags);
        Assert.Equal(0, process.GetOtherNotificationFlagsCallCount);
        Assert.Equal(otherCallsBeforeNoOp, process.SetOtherNotificationFlagsCallCount);
        Assert.Equal(gcCallsBeforeNoOp, process.SetGcNotificationCallCount);

        // Adding a second GC handler unions its generation mask.
        service.SetHandler("findroots", gcHandler, gcGenerations: ClrGcNotificationGeneration.Gen2);
        Assert.Equal(ClrGcNotificationGeneration.Gen0 | ClrGcNotificationGeneration.Gen2, process.GcGenerations);

        // Removing "stoponcatch" disables EXCEPTION_CATCH_ENTER, MODULE_LOAD, and Gen0; MODULE_UNLOAD and Gen2 stay enabled.
        Assert.True(service.RemoveHandler("stoponcatch"));
        Assert.Equal(0, service.StopCount);
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD, process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.Gen2, process.GcGenerations);

        // Removing "findroots" clears GC notifications while keeping "bpmd"'s MODULE_UNLOAD active.
        Assert.True(service.RemoveHandler("findroots"));
        Assert.Equal(0, service.StopCount);
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD, process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.None, process.GcGenerations);

        // Removing the last handler clears MODULE_UNLOAD and stops the service.
        Assert.True(service.RemoveHandler("bpmd"));
        Assert.Equal(1, service.StopCount);
        Assert.Equal((CLRDataOtherNotifyFlag)0, process.Flags);
    }

    [Fact]
    public static void NotificationFlagsDeferredRuntimeLoadAndDispose()
    {
        Host host = new(HostType.DbgEng);
        host.CreateServiceContainer();
        ContextService context = new(host);
        FakeClrDataProcess process = new();
        TestNotificationServiceBase service = new(context, process: null);

        TestNotificationHandler handler = new(stopOnModuleLoad: false);
        service.SetHandler("bpmd", handler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD, ClrGcNotificationGeneration.Any);
        Assert.Equal(1, service.StartWaitingCount);
        Assert.Equal(0, service.StartCount);
        Assert.Equal((CLRDataOtherNotifyFlag)0, process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.None, process.GcGenerations);

        // Once the runtime loads, Start() runs and both other flags and GC notifications are synced.
        service.SetCurrentProcess(process);
        Assert.False(service.TriggerRuntimeLoaded());
        Assert.Equal(1, service.StartCount);
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD, process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.Any, process.GcGenerations);

        // Disposing clears all flags and GC notifications and stops the service.
        service.Dispose();
        Assert.Equal((CLRDataOtherNotifyFlag)0, process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.None, process.GcGenerations);
        Assert.Equal(1, service.StopCount);
    }

    [Fact]
    public static void NotificationFlagsRollbackOnFailure()
    {
        Host host = new(HostType.DbgEng);
        host.CreateServiceContainer();
        ContextService context = new(host);
        FakeClrDataProcess process = new();
        using TestNotificationServiceBase service = new(context, process);

        TestNotificationHandler first = new(stopOnModuleLoad: false);
        TestNotificationHandler second = new(stopOnModuleLoad: false);
        service.SetHandler("bpmd", first, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD);
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD, process.Flags);

        // Fail SetGcNotification after SetOtherNotificationFlags succeeds; handler and flags must roll back.
        process.FailSetGcNotification = true;
        Assert.Throws<DiagnosticsException>(() =>
            service.SetHandler("findroots", second, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD, ClrGcNotificationGeneration.Gen1));

        Assert.False(service.HasHandler("findroots"));
        Assert.True(service.HasHandler("bpmd"));
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD, process.Flags);
        Assert.Equal(ClrGcNotificationGeneration.None, process.GcGenerations);
    }

    [Fact]
    public static void FlagGatedDispatchOnlyInvokesSubscribedHandlers()
    {
        Host host = new(HostType.DbgEng);
        host.CreateServiceContainer();
        ContextService context = new(host);
        FakeClrDataProcess process = new();
        using TestNotificationServiceBase service = new(context, process);

        TestNotificationHandler modHandler = new(stopOnModuleLoad: false);
        TestNotificationHandler catchHandler = new(stopOnModuleLoad: true, stopOnGcEvent: true);
        TestNotificationHandler gen0Handler = new(stopOnModuleLoad: true, stopOnGcEvent: false);
        TestNotificationHandler gen2Handler = new(stopOnModuleLoad: true, stopOnGcEvent: true);

        service.SetHandler("bpmd", modHandler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD);
        service.SetHandler("stoponcatch", catchHandler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER);
        service.SetHandler("findroots-gen0", gen0Handler, gcGenerations: ClrGcNotificationGeneration.Gen0);
        service.SetHandler("findroots-gen2", gen2Handler, gcGenerations: ClrGcNotificationGeneration.Gen2);

        // Module-load notification must only reach modHandler, not catchHandler or GC handlers.
        Assert.False(service.DispatchModuleLoaded());
        Assert.Equal(1, modHandler.ModuleLoadCount);
        Assert.Equal(0, catchHandler.ModuleLoadCount);
        Assert.Equal(0, gen0Handler.ModuleLoadCount);
        Assert.Equal(0, gen2Handler.ModuleLoadCount);

        // Gen0 GC notification must only reach gen0Handler, not gen2Handler or catchHandler.
        Assert.False(service.DispatchGcEvent(new GcEvtArgs { type = GcEvtArgs.GcEvt_t.GC_MARK_END, condemnedGeneration = (int)ClrGcNotificationGeneration.Gen0 }));
        Assert.Equal(1, gen0Handler.GcEventCount);
        Assert.Equal(0, gen2Handler.GcEventCount);
        Assert.Equal(0, catchHandler.GcEventCount);
        Assert.Equal(0, modHandler.GcEventCount);
    }

    [Fact]
    public static void RemoveHandlerDuringDispatchDefersFlagSyncAndSkipsStop()
    {
        Host host = new(HostType.DbgEng);
        host.CreateServiceContainer();
        ContextService context = new(host);
        FakeClrDataProcess process = new();
        using TestNotificationServiceBase service = new(context, process);

        int flagsCallsDuringCallback = -1;
        int stopCountDuringCallback = -1;
        SelfRemovingHandler handler = new(() =>
        {
            int callsBefore = process.SetOtherNotificationFlagsCallCount;
            Assert.True(service.RemoveHandler("oneshot"));
            Assert.False(service.HasHandler("oneshot"));
            flagsCallsDuringCallback = process.SetOtherNotificationFlagsCallCount - callsBefore;
            stopCountDuringCallback = service.StopCount;
        });

        service.SetHandler("oneshot", handler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD);
        Assert.Equal(1, service.StartCount);
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD, process.Flags);

        Assert.False(service.DispatchModuleLoaded());
        Assert.Equal(0, flagsCallsDuringCallback);
        Assert.Equal(0, stopCountDuringCallback);
        // Flags are cleared after Translate returns, while Stop() is deferred until Dispose().
        Assert.Equal((CLRDataOtherNotifyFlag)0, process.Flags);
        Assert.Equal(0, service.StopCount);

        service.Dispose();
        Assert.Equal(1, service.StopCount);
    }

    [Fact]
    public static void FindRootsWithoutInterface4ChecksDbgEngLastEvent()
    {
        (ServiceContainer target, CaptureConsoleService console, TestClrNotificationService notifications, _, CommandService commands) =
            CreateTestTarget(HostType.DbgEng);
        FakeDebugControl control = Assert.IsType<FakeDebugControl>(target.GetService<INativeDebugControl>());

        commands.Execute("findroots -gen 1", target);
        Assert.True(notifications.RaiseGcEvent(new GcEvtArgs { type = GcEvtArgs.GcEvt_t.GC_MARK_END, condemnedGeneration = (int)ClrGcNotificationGeneration.Gen1 }));

        // Non-CLRN last event (e.g. after continuing past the GC notification) must reject findroots <obj>.
        control.GetLastEventInformationHr = 0;
        control.LastEventType = DEBUG_EVENT.BREAKPOINT;
        commands.Execute("findroots 1000", target);
        Assert.Contains(console.OutputLines, line => line.Contains("can only be used after the debugger stopped on a CLRN GC notification", StringComparison.Ordinal));

        // First-chance CLRN exception passes the still-stopped check and proceeds into GCRootCommand (which requires IMemoryService).
        control.LastEventType = DEBUG_EVENT.EXCEPTION;
        control.LastExceptionCode = 0xE0444143;
        control.LastExceptionFirstChance = 1;
        DiagnosticsException ex = Assert.Throws<DiagnosticsException>(() => commands.Execute("findroots 1000", target));
        Assert.Contains("Memory service is unavailable", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HostType.DbgEng)]
    [InlineData(HostType.Lldb)]
    public static void FindRootsArmsGcNotificationRecordsGenAndDisarms(HostType hostType)
    {
        (ServiceContainer target, CaptureConsoleService console, TestClrNotificationService notifications, _, CommandService commands) =
            CreateTestTarget(hostType);

        commands.Execute("findroots -gen any", target);
        Assert.True(notifications.HasHandler("findroots"));
        Assert.Equal(ClrGcNotificationGeneration.Any, notifications.LastGcGenerations);

        bool shouldStop = notifications.RaiseGcEvent(new GcEvtArgs
        {
            type = GcEvtArgs.GcEvt_t.GC_MARK_END,
            condemnedGeneration = (int)ClrGcNotificationGeneration.Gen1,
        });
        Assert.True(shouldStop);
        Assert.False(notifications.HasHandler("findroots"));
        Assert.Contains("CLR notification: GC - Performing a gen 1 collection. Determined surviving objects...", console.OutputLines);
    }

    [Theory]
    [InlineData(HostType.DbgEng, "bp /1 0x1050")]
    [InlineData(HostType.Lldb, "breakpoint set --one-shot true --address 0x1050")]
    public static void StopOnCatchSetsOneShotBreakpointAndDisarms(HostType hostType, string expectedCommand)
    {
        (ServiceContainer target, CaptureConsoleService console, TestClrNotificationService notifications, List<string> executedCommands, CommandService commands) =
            CreateTestTarget(hostType);

        commands.Execute("stoponcatch", target);
        Assert.True(notifications.HasHandler("stoponcatch"));
        Assert.Equal(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER, notifications.LastFlags);
        Assert.Contains("Debuggee will break the next time a managed exception is caught during execution", console.OutputLines);

        bool shouldStop = notifications.RaiseExceptionCatcherEnter(new FakeMethodInstance(0x1000), 0x50);
        Assert.False(shouldStop);
        Assert.False(notifications.HasHandler("stoponcatch"));
        Assert.Equal([expectedCommand], executedCommands);
    }

    [Theory]
    [InlineData(HostType.DbgEng, Architecture.X64, 0x1050UL, "bp 0x1050")]
    [InlineData(HostType.Lldb, Architecture.X64, 0x1050UL, "breakpoint set --address 0x1050")]
    [InlineData(HostType.DbgEng, Architecture.Arm, 0x1051UL, "bp 0x1050")]
    [InlineData(HostType.Lldb, Architecture.Arm, 0x1050UL, "breakpoint set --address 0x1051")]
    public static void SetBreakpointFormatsAndSanitizesAddress(HostType hostType, Architecture architecture, ulong address, string expectedCommand)
    {
        (ServiceContainer targetServices, _, _, List<string> executedCommands, _) = CreateTestTarget(hostType, architecture);
        ITarget target = targetServices.GetService<ITarget>()!;
        target.SetBreakpoint(address);
        Assert.Equal([expectedCommand], executedCommands);
    }

    [Fact]
    public static unsafe void DbgEngDeferredRuntimeLoadRegistersLoadModuleCallbackAndCleansUp()
    {
        TestClient child = new();
        TestClient parent = new(child);
        parent.AddRef();
        INativeDebugClient debugger;
        try
        {
            debugger = UniqueComInterfaceMarshaller<INativeDebugClient>.ConvertToManaged((void*)parent.Interface)
                ?? throw new InvalidOperationException("Unable to marshal the test debugger client.");
        }
        finally
        {
            Marshal.Release(parent.Interface);
        }

        try
        {
            Host host = new(HostType.DbgEng);
            SOSHostingModule module = new();
            module.RegisterServices(host.ServiceManager);
            ServiceContainer global = host.CreateServiceContainer();
            ContextService context = new(host);
            global.AddService<IContextService>(context);
            global.AddService<INativeDebugClient>(debugger);
            global.AddService<INativeDebugControl>(new FakeDebugControl([]));

            ServiceContainer target = host.ServiceManager.CreateServiceContainer(ServiceScope.Target, global);
            target.AddService<ITarget>(new FakeLiveTarget(host, target));

            using IClrNotificationService service = target.GetService<IClrNotificationService>()!;
            RecordingHandler handler = new();

            service.SetHandler("bpmd", handler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD);
            Assert.True(child.HasCallbacks);
            Assert.Equal(DEBUG_EVENT.EXCEPTION | DEBUG_EVENT.LOAD_MODULE, child.GetInterestMask());

            Assert.True(service.RemoveHandler("bpmd"));
            Assert.False(child.HasCallbacks);
        }
        finally
        {
            if ((object)debugger is not ComObject proxy)
            {
                throw new InvalidOperationException("The test debugger client is not a COM proxy.");
            }
            ComWrapper.FinalReleaseUniqueProxy(proxy);
            parent.ReleaseWithCheck();
            child.ReleaseWithCheck();
        }
    }

    [Fact]
    public static void LldbDeferredRuntimeLoadInstallsRuntimeLoadedCallback()
    {
        Host host = new(HostType.Lldb);
        SOSHostingModule module = new();
        module.RegisterServices(host.ServiceManager);
        ServiceContainer global = host.CreateServiceContainer();
        ContextService context = new(host);
        List<string> commands = [];
        FakeLldbServices lldb = new(commands);
        global.AddService<IContextService>(context);
        global.AddService<INativeLldbServices>(lldb);

        ServiceContainer target = host.ServiceManager.CreateServiceContainer(ServiceScope.Target, global);
        target.AddService<ITarget>(new FakeLiveTarget(host, target));

        using IClrNotificationService service = target.GetService<IClrNotificationService>()!;
        RecordingHandler handler = new();

        service.SetHandler("bpmd", handler, CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD);
        Assert.NotEqual(IntPtr.Zero, lldb.RuntimeLoadedCallback);
        Assert.True(service.RemoveHandler("bpmd"));

        // Invoking the native callback after removal should return S_OK (continue) without crashing.
        int hr = lldb.InvokeRuntimeLoadedCallback();
        Assert.Equal(0, hr);
        Assert.Equal(0, handler.RuntimeLoadedCount);
    }

    private static (ServiceContainer Target, CaptureConsoleService Console, TestClrNotificationService Notifications, List<string> ExecutedCommands, CommandService Commands) CreateTestTarget(HostType hostType, Architecture architecture = Architecture.X64)
    {
        Host host = new(hostType);
        ServiceManager manager = host.ServiceManager;
        SOSHostingModule module = new();
        AnalysisModule analysis = new();
        module.RegisterServices(manager);
        analysis.RegisterServices(manager);
        ServiceContainer global = host.CreateServiceContainer();
        CaptureConsoleService console = new();
        ContextService context = new(host);
        global.AddService<IConsoleService>(console);
        global.AddService<IContextService>(context);

        List<string> executedCommands = [];
        if (hostType == HostType.DbgEng)
        {
            global.AddService<INativeDebugControl>(new FakeDebugControl(executedCommands));
        }
        else if (hostType == HostType.Lldb)
        {
            global.AddService<INativeLldbServices>(new FakeLldbServices(executedCommands));
        }

        ServiceContainer target = manager.CreateServiceContainer(ServiceScope.Target, global);
        TestClrNotificationService notifications = new();
        target.AddService<ITarget>(new FakeLiveTarget(host, target, architecture));
        target.AddService<IClrNotificationService>(notifications);

        CommandService commands = new();
        module.RegisterCommands(commands);
        analysis.RegisterCommands(commands);
        return (target, console, notifications, executedCommands, commands);
    }

    [Fact]
    public static unsafe void NativeDbgEngClientUsesSeparateCallbackClient()
    {
        TestClient child = new();
        TestClient parent = new(child);
        parent.AddRef();
        INativeDebugClient debugger;
        try
        {
            debugger = UniqueComInterfaceMarshaller<INativeDebugClient>.ConvertToManaged((void*)parent.Interface)
                ?? throw new InvalidOperationException("Unable to marshal the test debugger client.");
        }
        finally
        {
            Marshal.Release(parent.Interface);
        }

        try
        {
            Assert.Equal(0, debugger.CreateClient(out IntPtr clientPointer));
            INativeDebugClient client;
            try
            {
                client = UniqueComInterfaceMarshaller<INativeDebugClient>.ConvertToManaged((void*)clientPointer)
                    ?? throw new InvalidOperationException("Unable to marshal the child debugger client.");
            }
            finally
            {
                Marshal.Release(clientPointer);
            }

            try
            {
                TestEventCallbacks callbacks = new();
                Assert.Equal(0, client.SetEventCallbacks(callbacks));
                Assert.False(parent.HasCallbacks);
                Assert.Equal(DEBUG_EVENT.EXCEPTION, child.GetInterestMask());
                Assert.Equal((int)DEBUG_STATUS.GO_HANDLED, child.RaiseException(0xe0444143, 1));
                Assert.Equal(0xe0444143U, callbacks.ExceptionCode);
                Assert.True(callbacks.FirstChance);
                Assert.Equal((int)DEBUG_STATUS.GO_HANDLED, child.RaiseException(0xe0444143, 0));
                Assert.False(callbacks.FirstChance);
                Assert.Equal(0, client.SetEventCallbacks(null));
                Assert.False(child.HasCallbacks);
            }
            finally
            {
                if ((object)client is not ComObject proxy)
                {
                    throw new InvalidOperationException("The child debugger client is not a COM proxy.");
                }
                ComWrapper.FinalReleaseUniqueProxy(proxy);
            }
        }
        finally
        {
            if ((object)debugger is not ComObject proxy)
            {
                throw new InvalidOperationException("The test debugger client is not a COM proxy.");
            }
            ComWrapper.FinalReleaseUniqueProxy(proxy);
            parent.ReleaseWithCheck();
            child.ReleaseWithCheck();
        }
    }

    private sealed class TestClrNotificationService : IClrNotificationService
    {
        private readonly Dictionary<string, IClrNotificationHandler> _handlers = new(StringComparer.Ordinal);

        public CLRDataOtherNotifyFlag LastFlags { get; private set; }
        public ClrGcNotificationGeneration LastGcGenerations { get; private set; }

        public bool HasHandler(string name) => _handlers.ContainsKey(name);

        public void SetHandler(
            string name,
            IClrNotificationHandler handler,
            CLRDataOtherNotifyFlag flags = 0,
            ClrGcNotificationGeneration gcGenerations = ClrGcNotificationGeneration.None)
        {
            _handlers[name] = handler;
            LastFlags = flags;
            LastGcGenerations = gcGenerations;
        }

        public bool RemoveHandler(string name) => _handlers.Remove(name);

        public bool RaiseModuleLoaded()
        {
            bool shouldStop = false;
            IClrNotificationHandler[] snapshot = [.. _handlers.Values];
            foreach (IClrNotificationHandler handler in snapshot)
            {
                shouldStop |= handler.OnModuleLoaded(null);
            }
            return shouldStop;
        }

        public bool RaiseExceptionCatcherEnter(IXCLRDataMethodInstance? method, uint offset)
        {
            bool shouldStop = false;
            IClrNotificationHandler[] snapshot = [.. _handlers.Values];
            foreach (IClrNotificationHandler handler in snapshot)
            {
                shouldStop |= handler.ExceptionCatcherEnter(method, offset);
            }
            return shouldStop;
        }

        public bool RaiseGcEvent(GcEvtArgs args)
        {
            bool shouldStop = false;
            IClrNotificationHandler[] snapshot = [.. _handlers.Values];
            foreach (IClrNotificationHandler handler in snapshot)
            {
                shouldStop |= handler.OnGcEvent(args);
            }
            return shouldStop;
        }

        public void Dispose() => _handlers.Clear();
    }

    private sealed unsafe class FakeDebugControl(List<string> commands) : INativeDebugControl
    {
        public DEBUG_EVENT LastEventType { get; set; }
        public uint LastExceptionCode { get; set; }
        public uint LastExceptionFirstChance { get; set; }
        public int GetLastEventInformationHr { get; set; } = HResult.E_FAIL;
        public int Execute(DEBUG_OUTCTL outputControl, byte* command, DEBUG_EXECUTE flags)
        {
            commands.Add(Marshal.PtrToStringUTF8((IntPtr)command) ?? string.Empty);
            return 0;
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
        public int GetLastEventInformation(
            out DEBUG_EVENT type,
            out uint processId,
            out uint threadId,
            void* extraInformation,
            uint extraInformationSize,
            uint* extraInformationUsed,
            byte* description,
            uint descriptionSize,
            uint* descriptionUsed)
        {
            type = LastEventType;
            processId = 0;
            threadId = 0;
            if (GetLastEventInformationHr == 0 && extraInformation is not null && extraInformationSize >= (uint)sizeof(DEBUG_LAST_EVENT_INFO_EXCEPTION))
            {
                DEBUG_LAST_EVENT_INFO_EXCEPTION* info = (DEBUG_LAST_EVENT_INFO_EXCEPTION*)extraInformation;
                *info = default;
                info->ExceptionRecord.ExceptionCode = LastExceptionCode;
                info->FirstChance = LastExceptionFirstChance;
                if (extraInformationUsed is not null)
                {
                    *extraInformationUsed = (uint)sizeof(DEBUG_LAST_EVENT_INFO_EXCEPTION);
                }
            }
            else if (extraInformationUsed is not null)
            {
                *extraInformationUsed = 0;
            }
            if (descriptionUsed is not null)
            {
                *descriptionUsed = 0;
            }
            return GetLastEventInformationHr;
        }
    }

    private sealed unsafe class FakeLldbServices(List<string> commands) : INativeLldbServices
    {
        public IntPtr RuntimeLoadedCallback { get; private set; }

        public int Execute(uint outputControl, byte* command, uint flags)
        {
            commands.Add(Marshal.PtrToStringUTF8((IntPtr)command) ?? string.Empty);
            return 0;
        }

        public int SetRuntimeLoadedCallback(IntPtr callback)
        {
            RuntimeLoadedCallback = callback;
            return 0;
        }

        public int InvokeRuntimeLoadedCallback()
        {
            delegate* unmanaged[Cdecl]<IntPtr, int> fn = (delegate* unmanaged[Cdecl]<IntPtr, int>)RuntimeLoadedCallback;
            return fn(IntPtr.Zero);
        }

        public int GetOperatingSystem(out int operatingSystem) => throw new NotImplementedException();
        public int GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier) => throw new NotImplementedException();
        public int GetProcessorType(out IMAGE_FILE_MACHINE type) => throw new NotImplementedException();
        public int AddCommand(byte* command, byte* help, IntPtr* aliases, int numberOfAliases) => throw new NotImplementedException();
        public void OutputString(DEBUG_OUTPUT mask, byte* message) => throw new NotImplementedException();
        public int ReadVirtual(ulong offset, byte* buffer, uint bufferSize, out int bytesRead) => throw new NotImplementedException();
        public int WriteVirtual(ulong offset, byte* buffer, uint bufferSize, out int bytesWritten) => throw new NotImplementedException();
        public int GetNumberModules(out uint loaded, out uint unloaded) => throw new NotImplementedException();
        public int GetModuleByIndex(uint index, out ulong baseAddress) => throw new NotImplementedException();
        public int GetModuleNames(uint index, ulong baseAddress, byte* imageNameBuffer, uint imageNameBufferSize, out uint imageNameSize, byte* moduleNameBuffer, uint moduleNameBufferSize, uint* moduleNameSize, byte* loadedImageNameBuffer, uint loadedImageNameBufferSize, uint* loadedImageNameSize) => throw new NotImplementedException();
        public int GetModuleInfo(uint index, out ulong moduleBase, out ulong moduleSize, out uint timestamp, out uint checksum) => throw new NotImplementedException();
        public int GetModuleVersionInformation(uint index, ulong baseAddress, byte* item, byte* buffer, uint bufferSize, uint* versionInfoSize) => throw new NotImplementedException();
        public int GetModuleByModuleName(byte* name, uint startIndex, out uint index, out ulong baseAddress) => throw new NotImplementedException();
        public int GetNumberThreads(out uint number) => throw new NotImplementedException();
        public int GetThreadIdsByIndex(uint start, uint count, uint* ids, uint* sysIds) => throw new NotImplementedException();
        public int GetThreadContextBySystemId(uint sysId, uint contextFlags, uint contextSize, byte* context) => throw new NotImplementedException();
        public int GetCurrentProcessSystemId(out uint sysId) => throw new NotImplementedException();
        public int GetCurrentThreadSystemId(out uint sysId) => throw new NotImplementedException();
        public int SetCurrentThreadSystemId(uint sysId) => throw new NotImplementedException();
        public int GetThreadTeb(uint sysId, out ulong teb) => throw new NotImplementedException();
        public int VirtualUnwind(uint threadId, int contextSize, byte* context) => throw new NotImplementedException();
        public int GetSymbolPath(byte* buffer, uint bufferSize, out uint pathSize) => throw new NotImplementedException();
        public int GetSymbolByOffset(int moduleIndex, ulong offset, byte* nameBuffer, int nameBufferSize, out uint nameSize, out ulong displacement) => throw new NotImplementedException();
        public int GetOffsetBySymbol(int moduleIndex, byte* name, out ulong offset) => throw new NotImplementedException();
        public int GetTypeId(int moduleIndex, byte* typeName, out ulong typeId) => throw new NotImplementedException();
        public int GetFieldOffset(int moduleIndex, byte* typeName, ulong typeId, byte* fieldName, out uint offset) => throw new NotImplementedException();
        public uint GetOutputWidth() => throw new NotImplementedException();
        public int SupportsDml(uint* supported) => throw new NotImplementedException();
        public void OutputDmlString(DEBUG_OUTPUT mask, byte* message) => throw new NotImplementedException();
        public int AddModuleSymbol(IntPtr param, byte* symbolFileName) => throw new NotImplementedException();
        public int GetLastEventInformation(out uint type, out uint processId, out int threadId, void* extraInformation, int extraInformationSize, uint* extraInformationUsed, byte* description, int descriptionSize, uint* descriptionUsed) => throw new NotImplementedException();
        public void FlushCheck() => throw new NotImplementedException();
        public int ExecuteHostCommand(byte* commandLine, IntPtr callback) => throw new NotImplementedException();
        public int GetDacSignatureVerificationSettings(int* dacSignatureVerificationEnabled) => throw new NotImplementedException();
        public int GetDebuggerStackTrace(uint threadId, DebuggerStackFrame* frames, int maxFrames, out uint framesFilled) => throw new NotImplementedException();
        public int EvaluateExpression(byte* expression, out ulong value) => throw new NotImplementedException();
        public int SetExceptionCallback(IntPtr callback) => throw new NotImplementedException();
        public int ClearExceptionCallback() => throw new NotImplementedException();
        public int Disassemble(ulong offset, uint flags, IntPtr buffer, uint bufferSize, out uint disassemblySize, out ulong endOffset) => throw new NotImplementedException();
        public int GetSymbolOptions(out uint options) => throw new NotImplementedException();
        public int GetNameByOffset(ulong offset, byte* nameBuffer, uint nameBufferSize, out uint nameSize, out ulong displacement) => throw new NotImplementedException();
        public int GetLineByOffset(ulong offset, out uint line, byte* buffer, uint bufferSize, out uint size, out ulong displacement) => throw new NotImplementedException();
        public int GetSourceFileLineOffsets(byte* file, ulong* buffer, uint bufferLines, out uint fileLines) => throw new NotImplementedException();
        public int FindSourceFile(uint startElement, byte* file, uint flags, out uint foundElement, byte* buffer, uint bufferSize, out uint foundSize) => throw new NotImplementedException();
    }

    private sealed class TestNotificationServiceBase(IContextService context, FakeClrDataProcess? process)
        : ClrNotificationServiceBase(context)
    {
        private FakeClrDataProcess? _process = process;

        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int StartWaitingCount { get; private set; }
        public int StopWaitingCount { get; private set; }

        protected override void Start() => StartCount++;
        protected override void Stop() => StopCount++;
        protected override void StartWaitingForRuntime() => StartWaitingCount++;
        protected override void StopWaitingForRuntime() => StopWaitingCount++;

        public void SetCurrentProcess(FakeClrDataProcess? process) => _process = process;
        public bool TriggerRuntimeLoaded() => HandleRuntimeLoaded();

        protected override bool TryGetCurrentClrDataProcess([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IXCLRDataProcess? clrProcess)
        {
            clrProcess = _process;
            return _process is not null;
        }

        public bool DispatchModuleLoaded()
        {
            _process!.NextDispatch = notify => notify.OnModuleLoaded(null);
            return DispatchNotification(_process, default);
        }

        public bool DispatchGcEvent(GcEvtArgs args)
        {
            _process!.NextDispatch = notify => ((IXCLRDataExceptionNotification3)notify).OnGcEvent(args);
            return DispatchNotification(_process, default);
        }
    }

    private sealed unsafe class FakeClrDataProcess(CLRDataOtherNotifyFlag initialFlags = 0) : IXCLRDataProcess2
    {
        public CLRDataOtherNotifyFlag Flags { get; private set; } = initialFlags;
        public ClrGcNotificationGeneration GcGenerations { get; private set; }
        public int GetOtherNotificationFlagsCallCount { get; private set; }
        public int SetOtherNotificationFlagsCallCount { get; private set; }
        public int SetGcNotificationCallCount { get; private set; }
        public bool FailSetGcNotification { get; set; }
        public Func<IXCLRDataExceptionNotification, int>? NextDispatch { get; set; }

        public int GetOtherNotificationFlags(uint* flags)
        {
            GetOtherNotificationFlagsCallCount++;
            *flags = (uint)Flags;
            return 0;
        }

        public int SetOtherNotificationFlags(uint flags)
        {
            SetOtherNotificationFlagsCallCount++;
            Flags = (CLRDataOtherNotifyFlag)flags;
            return 0;
        }

        public int GetGcNotification(GcEvtArgs* gcEvtArgs)
        {
            gcEvtArgs->type = GcEvtArgs.GcEvt_t.GC_MARK_END;
            gcEvtArgs->condemnedGeneration = (int)GcGenerations;
            return 0;
        }

        public int SetGcNotification(GcEvtArgs gcEvtArgs)
        {
            SetGcNotificationCallCount++;
            if (FailSetGcNotification)
            {
                return unchecked((int)0x80004005);
            }
            // Mirror runtime/cDAC behavior: 0 clears all bits; non-zero ORs into existing flags.
            if (gcEvtArgs.condemnedGeneration == 0)
            {
                GcGenerations = ClrGcNotificationGeneration.None;
            }
            else
            {
                GcGenerations |= (ClrGcNotificationGeneration)gcEvtArgs.condemnedGeneration;
            }
            return 0;
        }

        public int TranslateExceptionRecordToNotification(Microsoft.Diagnostics.DataContractReader.Legacy.EXCEPTION_RECORD64* record, IXCLRDataExceptionNotification notify) =>
            NextDispatch?.Invoke(notify) ?? 0;

        public int Flush() => 0;
        public int StartEnumTasks(ulong* handle) => throw new NotImplementedException();
        public int EnumTask(ulong* handle, DacComNullableByRef<IXCLRDataTask> task) => throw new NotImplementedException();
        public int EndEnumTasks(ulong handle) => throw new NotImplementedException();
        public int GetTaskByOSThreadID(uint osThreadID, DacComNullableByRef<IXCLRDataTask> task) => throw new NotImplementedException();
        public int GetTaskByUniqueID(ulong taskID, DacComNullableByRef<IXCLRDataTask> task) => throw new NotImplementedException();
        public int GetFlags(uint* flags) => throw new NotImplementedException();
#pragma warning disable CS8500
        public int IsSameObject(IXCLRDataProcess* process) => throw new NotImplementedException();
#pragma warning restore CS8500
        public int GetManagedObject(DacComNullableByRef<IXCLRDataValue> value) => throw new NotImplementedException();
        public int GetDesiredExecutionState(uint* state) => throw new NotImplementedException();
        public int SetDesiredExecutionState(uint state) => throw new NotImplementedException();
        public int GetAddressType(ClrDataAddress address, CLRDataAddressType* type) => throw new NotImplementedException();
        public int GetRuntimeNameByAddress(ClrDataAddress address, uint flags, uint bufLen, uint* nameLen, char* nameBuf, ClrDataAddress* displacement) => throw new NotImplementedException();
        public int StartEnumAppDomains(ulong* handle) => throw new NotImplementedException();
        public int EnumAppDomain(ulong* handle, DacComNullableByRef<IXCLRDataAppDomain> appDomain) => throw new NotImplementedException();
        public int EndEnumAppDomains(ulong handle) => throw new NotImplementedException();
        public int GetAppDomainByUniqueID(ulong id, DacComNullableByRef<IXCLRDataAppDomain> appDomain) => throw new NotImplementedException();
        public int StartEnumAssemblies(ulong* handle) => throw new NotImplementedException();
        public int EnumAssembly(ulong* handle, DacComNullableByRef<IXCLRDataAssembly> assembly) => throw new NotImplementedException();
        public int EndEnumAssemblies(ulong handle) => throw new NotImplementedException();
        public int StartEnumModules(ulong* handle) => throw new NotImplementedException();
        public int EnumModule(ulong* handle, DacComNullableByRef<IXCLRDataModule> mod) => throw new NotImplementedException();
        public int EndEnumModules(ulong handle) => throw new NotImplementedException();
        public int GetModuleByAddress(ClrDataAddress address, DacComNullableByRef<IXCLRDataModule> mod) => throw new NotImplementedException();
        public int StartEnumMethodInstancesByAddress(ClrDataAddress address, IXCLRDataAppDomain? appDomain, ulong* handle) => throw new NotImplementedException();
        public int EnumMethodInstanceByAddress(ulong* handle, DacComNullableByRef<IXCLRDataMethodInstance> method) => throw new NotImplementedException();
        public int EndEnumMethodInstancesByAddress(ulong handle) => throw new NotImplementedException();
        public int GetDataByAddress(ClrDataAddress address, uint flags, IXCLRDataAppDomain? appDomain, IXCLRDataTask? tlsTask, uint bufLen, uint* nameLen, char* nameBuf, DacComNullableByRef<IXCLRDataValue> value, ClrDataAddress* displacement) => throw new NotImplementedException();
        public int GetExceptionStateByExceptionRecord(Microsoft.Diagnostics.DataContractReader.Legacy.EXCEPTION_RECORD64* record, DacComNullableByRef<IXCLRDataExceptionState> exState) => throw new NotImplementedException();
        public int Request(uint reqCode, uint inBufferSize, byte* inBuffer, uint outBufferSize, byte* outBuffer) => throw new NotImplementedException();
        public int CreateMemoryValue(IXCLRDataAppDomain? appDomain, IXCLRDataTask? tlsTask, IXCLRDataTypeInstance? type, ClrDataAddress addr, DacComNullableByRef<IXCLRDataValue> value) => throw new NotImplementedException();
        public int SetAllTypeNotifications(IXCLRDataModule? mod, uint flags) => throw new NotImplementedException();
        public int SetAllCodeNotifications(IXCLRDataModule? mod, uint flags) => throw new NotImplementedException();
        public int GetTypeNotifications(uint numTokens, void** mods, IXCLRDataModule? singleMod, uint[]? tokens, uint[]? flags) => throw new NotImplementedException();
        public int SetTypeNotifications(uint numTokens, void** mods, IXCLRDataModule? singleMod, uint[]? tokens, uint[]? flags, uint singleFlags) => throw new NotImplementedException();
        public int GetCodeNotifications(uint numTokens, void** mods, IXCLRDataModule? singleMod, uint[]? tokens, uint[]? flags) => throw new NotImplementedException();
        public int SetCodeNotifications(uint numTokens, void** mods, IXCLRDataModule? singleMod, uint[]? tokens, uint[]? flags, uint singleFlags) => throw new NotImplementedException();
        public int StartEnumMethodDefinitionsByAddress(ClrDataAddress address, ulong* handle) => throw new NotImplementedException();
        public int EnumMethodDefinitionByAddress(ulong* handle, DacComNullableByRef<IXCLRDataMethodDefinition> method) => throw new NotImplementedException();
        public int EndEnumMethodDefinitionsByAddress(ulong handle) => throw new NotImplementedException();
        public int FollowStub(uint inFlags, ClrDataAddress inAddr, void* inBuffer, ClrDataAddress* outAddr, void* outBuffer, uint* outFlags) => throw new NotImplementedException();
        public int FollowStub2(IXCLRDataTask? task, uint inFlags, ClrDataAddress inAddr, void* inBuffer, ClrDataAddress* outAddr, void* outBuffer, uint* outFlags) => throw new NotImplementedException();
        public int DumpNativeImage(ClrDataAddress loadedBase, char* name, void* display, void* libSupport, void* dis) => throw new NotImplementedException();
    }

    private sealed unsafe class FakeMethodInstance(ulong entryAddress) : IXCLRDataMethodInstance
    {
        public int GetRepresentativeEntryAddress(ClrDataAddress* addr)
        {
            *addr = new ClrDataAddress(entryAddress);
            return 0;
        }

        public int GetTypeInstance(DacComNullableByRef<IXCLRDataTypeInstance> typeInstance) => throw new NotImplementedException();
        public int GetDefinition(DacComNullableByRef<IXCLRDataMethodDefinition> methodDefinition) => throw new NotImplementedException();
        public int GetTokenAndScope(uint* token, DacComNullableByRef<IXCLRDataModule> mod) => throw new NotImplementedException();
        public int GetName(uint flags, uint bufLen, uint* nameLen, char* nameBuf) => throw new NotImplementedException();
        public int GetFlags(uint* flags) => throw new NotImplementedException();
#pragma warning disable CS8500
        public int IsSameObject(IXCLRDataMethodInstance* method) => throw new NotImplementedException();
#pragma warning restore CS8500
        public int GetEnCVersion(uint* version) => throw new NotImplementedException();
        public int GetNumTypeArguments(uint* numTypeArgs) => throw new NotImplementedException();
        public int GetTypeArgumentByIndex(uint index, DacComNullableByRef<IXCLRDataTypeInstance> typeArg) => throw new NotImplementedException();
        public int GetILOffsetsByAddress(ClrDataAddress address, uint offsetsLen, uint* offsetsNeeded, uint* ilOffsets) => throw new NotImplementedException();
        public int GetAddressRangesByILOffset(uint ilOffset, uint rangesLen, uint* rangesNeeded, ClrDataAddressRange[]? addressRanges) => throw new NotImplementedException();
        public int GetILAddressMap(uint mapLen, uint* mapNeeded, ClrDataILAddressMap[]? maps) => throw new NotImplementedException();
        public int StartEnumExtents(ulong* handle) => throw new NotImplementedException();
        public int EnumExtent(ulong* handle, ClrDataAddressRange* extent) => throw new NotImplementedException();
        public int EndEnumExtents(ulong handle) => throw new NotImplementedException();
        public int Request(uint reqCode, uint inBufferSize, byte* inBuffer, uint outBufferSize, byte* outBuffer) => throw new NotImplementedException();
    }

    private sealed class FakeLiveTarget(IHost host, IServiceProvider services, Architecture architecture = Architecture.X64) : ITarget
    {
        public int FlushCount { get; private set; }
        public IHost Host => host;
        public OSPlatform OperatingSystem => OSPlatform.Windows;
        public Architecture Architecture => architecture;
        public int Id => 1;
        public bool IsDump => false;
        public uint? ProcessId => 1234;
        public IServiceEvent OnFlushEvent { get; } = new ServiceEvent();
        public IServiceEvent OnDestroyEvent { get; } = new ServiceEvent();
        public IServiceProvider Services => services;
        public void Flush() => FlushCount++;
        public void Destroy() { }
    }

    private sealed class SelfRemovingHandler(Action onModuleLoad) : IClrNotificationHandler
    {
        public bool OnModuleLoaded(IXCLRDataModule? module)
        {
            onModuleLoad();
            return false;
        }
    }

    private sealed class TestNotificationHandler(bool stopOnModuleLoad, bool stopOnGcEvent = false) : IClrNotificationHandler
    {
        public int ModuleLoadCount { get; private set; }
        public int GcEventCount { get; private set; }

        public bool OnModuleLoaded(IXCLRDataModule? module)
        {
            ModuleLoadCount++;
            return stopOnModuleLoad;
        }

        public bool OnGcEvent(GcEvtArgs args)
        {
            GcEventCount++;
            return stopOnGcEvent;
        }
    }

    private sealed class RecordingHandler : IClrNotificationHandler
    {
        public int RuntimeLoadedCount { get; private set; }
        public bool OnRuntimeLoaded()
        {
            RuntimeLoadedCount++;
            return false;
        }
    }

    private sealed class TestClient : COMCallableIUnknown
    {
        private readonly TestClient? _child;
        private IntPtr _callbacks;

        internal TestClient(TestClient? child = null)
        {
            _child = child;
            VTableBuilder builder = AddInterface(typeof(INativeDebugClient).GUID, validate: false);
            for (int slot = 3; slot < 30; slot++)
            {
                builder.AddMethod(new UnusedDelegate(_ => unchecked((int)0x80004001)));
            }
            builder.AddMethod(new CreateClientDelegate(CreateClient));
            for (int slot = 31; slot < 46; slot++)
            {
                builder.AddMethod(new UnusedDelegate(_ => unchecked((int)0x80004001)));
            }
            builder.AddMethod(new SetEventCallbacksDelegate(SetEventCallbacks));
            Interface = builder.Complete();
            AddRef();
        }

        internal IntPtr Interface { get; }
        internal bool HasCallbacks => _callbacks != IntPtr.Zero;

        private int CreateClient(IntPtr self, out IntPtr client)
        {
            if (_child is null)
            {
                client = IntPtr.Zero;
                return unchecked((int)0x80004001);
            }
            _child.AddRef();
            client = _child.Interface;
            return 0;
        }

        private int SetEventCallbacks(IntPtr self, IntPtr callbacks)
        {
            if (_callbacks != IntPtr.Zero)
            {
                Marshal.Release(_callbacks);
            }
            _callbacks = callbacks;
            if (callbacks != IntPtr.Zero)
            {
                Marshal.AddRef(callbacks);
            }
            return 0;
        }

        internal DEBUG_EVENT GetInterestMask()
        {
            IntPtr vtable = Marshal.ReadIntPtr(_callbacks);
            GetInterestMaskDelegate callback = Marshal.GetDelegateForFunctionPointer<GetInterestMaskDelegate>(
                Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size));
            Assert.Equal(0, callback(_callbacks, out DEBUG_EVENT mask));
            return mask;
        }

        internal unsafe int RaiseException(uint code, uint firstChance)
        {
            IntPtr vtable = Marshal.ReadIntPtr(_callbacks);
            ExceptionDelegate callback = Marshal.GetDelegateForFunctionPointer<ExceptionDelegate>(
                Marshal.ReadIntPtr(vtable, 5 * IntPtr.Size));
            DbgEngExceptionRecord record = new() { ExceptionCode = code };
            return callback(_callbacks, &record, firstChance);
        }

        protected override void Destroy()
        {
            if (_callbacks != IntPtr.Zero)
            {
                Marshal.Release(_callbacks);
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int UnusedDelegate(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int CreateClientDelegate(IntPtr self, out IntPtr client);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int SetEventCallbacksDelegate(IntPtr self, IntPtr callbacks);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetInterestMaskDelegate(IntPtr self, out DEBUG_EVENT mask);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private unsafe delegate int ExceptionDelegate(IntPtr self, DbgEngExceptionRecord* record, uint firstChance);
    }

    [GeneratedComClass]
    private sealed partial class TestEventCallbacks : INativeDebugEventCallbacks
    {
        public uint ExceptionCode { get; private set; }
        public bool FirstChance { get; private set; }

        public int GetInterestMask(out DEBUG_EVENT mask)
        {
            mask = DEBUG_EVENT.EXCEPTION;
            return 0;
        }
        public unsafe int Exception(DbgEngExceptionRecord* record, uint firstChance)
        {
            ExceptionCode = record->ExceptionCode;
            FirstChance = firstChance != 0;
            return (int)DEBUG_STATUS.GO_HANDLED;
        }

        public int Breakpoint(IntPtr breakpoint) => (int)DEBUG_STATUS.NO_CHANGE;
        public int CreateThread(ulong handle, ulong dataOffset, ulong startOffset) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ExitThread(uint exitCode) => (int)DEBUG_STATUS.NO_CHANGE;
        public unsafe int CreateProcess(ulong imageFileHandle, ulong handle, ulong baseOffset, uint moduleSize, byte* moduleName, byte* imageName, uint checksum, uint timeDateStamp, ulong initialThreadHandle, ulong threadDataOffset, ulong startOffset) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ExitProcess(uint exitCode) => (int)DEBUG_STATUS.NO_CHANGE;
        public unsafe int LoadModule(ulong imageFileHandle, ulong baseOffset, uint moduleSize, byte* moduleName, byte* imageName, uint checksum, uint timeDateStamp) => (int)DEBUG_STATUS.NO_CHANGE;
        public unsafe int UnloadModule(byte* imageBaseName, ulong baseOffset) => (int)DEBUG_STATUS.NO_CHANGE;
        public int SystemError(uint error, uint level) => (int)DEBUG_STATUS.NO_CHANGE;
        public int SessionStatus(DEBUG_SESSION status) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ChangeDebuggeeState(DEBUG_CDS flags, ulong argument) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ChangeEngineState(DEBUG_CES flags, ulong argument) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ChangeSymbolState(DEBUG_CSS flags, ulong argument) => (int)DEBUG_STATUS.NO_CHANGE;
    }
}
