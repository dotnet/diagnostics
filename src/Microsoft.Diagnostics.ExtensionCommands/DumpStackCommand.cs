// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumpstack", Help = "Scans the current stack, or all runtime threads with -all, for native and managed return addresses.")]
    [Command(Name = "eestack", DefaultOptions = "-all", Help = "Scans each runtime thread's stack for native and managed return addresses.")]
    public sealed class DumpStackCommand : CommandBase
    {
        private readonly ITarget _target;
        private readonly INativeDebugControl? _control;
        private readonly INativeDebugSymbols? _dbgEngSymbols;
        private readonly INativeLldbServices? _lldbServices;
        private readonly StackReturnAddress _returnAddresses;
        private ISOSDacInterface? _dac;
        private ulong[]? _exceptionReturns;

        public DumpStackCommand(IServiceProvider services)
            : base(services)
        {
            _target = services.GetRequiredService<ITarget>();
            Memory = services.GetRequiredService<IMemoryService>();
            Threads = services.GetRequiredService<IThreadService>();
            _control = services.GetService<INativeDebugControl>();
            _dbgEngSymbols = services.GetService<INativeDebugSymbols>();
            _lldbServices = services.GetService<INativeLldbServices>();
            _returnAddresses = new(Memory, _target.Architecture, _target.OperatingSystem);
        }

        [Argument<string[]>(Name = "range", Help = "Optional start and end stack addresses for the current thread.")]
        public string[]? Range { get; set; }

        [Option<bool>(Name = "--all", Aliases = new[] { "-all" }, Help = "Scan all runtime threads.")]
        public bool All { get; set; }

        [Option<bool>(Name = "-short", Help = "With -all, only scan threads that hold locks, are hijacked, or are running managed code.")]
        public bool Short { get; set; }

        [Option<bool>(Name = "-n", Help = "Suppress native source lines.")]
        public bool SuppressSourceLines { get; set; }

        [Option<bool>(Name = "-unwind", Help = "Accepted for compatibility; the command scans stack memory.")]
        public bool Unwind { get; set; }

        [Option<bool>(Name = "-EE", Help = "Only display managed frames.")]
        public bool ManagedOnly { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        private IMemoryService Memory { get; }
        private IThreadService Threads { get; }

        private bool Dml => _target.Host.HostType == HostType.DbgEng && (DmlEnabled || Console.SupportsDml);

        public override void Invoke()
        {
            if (_target.Host.HostType is not (HostType.DbgEng or HostType.Lldb))
            {
                throw new DiagnosticsException("This command requires a debugger.");
            }
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }

            if (All)
            {
                if (Range is { Length: > 0 })
                {
                    throw new DiagnosticsException("Stack addresses can only be specified for the current thread.");
                }
                InitializeDac(required: true);
                ScanAllThreads();
                return;
            }
            if (Short)
            {
                throw new DiagnosticsException("-short requires -all.");
            }
            if (Range?.Length > 2)
            {
                throw new DiagnosticsException("Specify at most a start and an end stack address.");
            }
            ulong top = ParseBound(0);
            ulong end = ParseBound(1);
            IThread thread = Services.GetRequiredService<IContextService>().GetCurrentThread()
                ?? throw new DiagnosticsException("No current thread.");
            InitializeDac(required: ManagedOnly);
            WriteLine($"OS Thread Id: 0x{thread.ThreadId:x} ({thread.ThreadIndex})");
            Scan(thread, top, end);
        }

        private void InitializeDac(bool required)
        {
            RuntimeWrapper? runtime = Services.GetService<RuntimeWrapper>();
            if (runtime is null)
            {
                if (required)
                {
                    throw new DiagnosticsException(ClrRuntimeCommandBase.RuntimeNotFoundMessage);
                }
                return;
            }

            int hr = runtime.GetSosDac(out ISOSDacInterface dac);
            if (hr < 0)
            {
                string message = $"Unable to acquire ISOSDacInterface (0x{hr:X8}).";
                if (required)
                {
                    throw new DiagnosticsException(message);
                }
                WriteLine($"{message} Only native frames will be shown.");
                return;
            }

            _dac = dac;
        }

        private bool WarnIfMinidumpSafeMode()
        {
            if (Services.GetService<INativeDebuggerDumpService>()?.IsMinidumpSafeModeEnabled() != 0)
            {
                return false;
            }

            WriteLine("This command is not supported in a minidump without full memory");
            WriteLine("To try the command anyway, run !MinidumpMode 0");
            return true;
        }

        private ulong ParseBound(int index)
        {
            if (Range is null || index >= Range.Length)
            {
                return 0;
            }
            string text = Range[index];
            if (TryParseAddress(text, out ulong address) ||
                (!string.IsNullOrWhiteSpace(text) && Services.GetService<INativeDebuggerExpressionService>()?.EvaluateExpression(text, out address) == 0))
            {
                return AsTargetAddress(address);
            }
            throw new DiagnosticsException($"Invalid parameter {text}");
        }

        private void ScanAllThreads()
        {
            const int Hijacked = 0x80;
            DacThreadStore store = new(_dac!, Memory, Console.CancellationToken);
            ILookup<uint, IThread> debuggerThreads = Threads.EnumerateThreads().ToLookup(thread => thread.ThreadId);
            foreach ((_, DacpThreadData data) in store.Enumerate(store.Read().firstThread))
            {
                IThread? thread = debuggerThreads[unchecked((uint)data.osThreadId)].FirstOrDefault();
                if (thread is null)
                {
                    continue;
                }

                WriteLine("---------------------------------------------");
                WriteLine($"Thread {thread.ThreadIndex,3}");
                if (!Short || data.lockCount > 0 || (data.state & Hijacked) != 0 ||
                    (thread.TryGetRegisterValue(Threads.InstructionPointerIndex, out ulong ip) && GetMethodDesc(ip) != 0))
                {
                    Scan(thread, 0, 0);
                }
            }
        }

        private void Scan(IThread thread, ulong top, ulong end)
        {
            if (top == 0 && !thread.TryGetRegisterValue(Threads.StackPointerIndex, out top))
            {
                WriteLine($"Unable to get the stack pointer for thread {thread.ThreadId:x}.");
                return;
            }

            int pointerSize = Memory.PointerSize;
            if (end == 0)
            {
                ulong teb = _target.OperatingSystem == OSPlatform.Windows ? thread.GetThreadTeb() : 0;
                if (teb != 0 && Memory.ReadPointer(teb + (uint)pointerSize, out ulong stackBase) &&
                    Memory.ReadPointer(teb + 2U * (uint)pointerSize, out ulong stackLimit) && top > stackLimit && top <= stackBase)
                {
                    end = stackBase;
                }
                else
                {
                    WriteLine("TEB information is not available so a stack size of 0xFFFF is assumed");
                    end = top + Math.Min(0xFFFFUL, (pointerSize == 4 ? uint.MaxValue : ulong.MaxValue) - top);
                }
            }
            if (end < top)
            {
                WriteLine("Wrong option: stack selection wrong");
                return;
            }

            bool showSourceLines = !SuppressSourceLines && (_lldbServices is not null ||
                (_dbgEngSymbols?.GetSymbolOptions(out SYMOPT options) == 0 && (options & SYMOPT.LOAD_LINES) != 0));
            Write("Current frame: ");
            if (thread.TryGetRegisterValue(Threads.InstructionPointerIndex, out ulong currentIp))
            {
                WriteCall(null, currentIp, showSourceLines);
            }
            WriteLine();
            WriteLine(_target.Architecture switch
            {
                Architecture.X86 => "ChildEBP RetAddr  Caller, Callee",
                Architecture.X64 => "Child-SP         RetAddr          Caller, Callee",
                Architecture.Arm => "ChildFP  RetAddr  Caller, Callee",
                _ => "ChildFP          RetAddr          Caller, Callee",
            });

            ulong stride = (uint)pointerSize;
            uint pageSize = _control?.GetPageSize(out uint size) == 0 && size != 0 ? size : 4096;
            for (ulong slot = top & ~(stride - 1); slot < end;)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                if (!Memory.ReadPointer(slot, out ulong candidate))
                {
                    // A reduced dump can omit stack pages entirely.
                    ulong nextPage = unchecked(slot - slot % pageSize + pageSize);
                    if (nextPage <= slot)
                    {
                        break;
                    }
                    slot = nextPage;
                    continue;
                }
                if (_returnAddresses.TryDecode(candidate, out ulong returnAddress, out ulong? callee))
                {
                    bool wrote = WriteCall(slot >= stride ? slot - stride : 0, returnAddress, showSourceLines);
                    if (wrote && !ManagedOnly && callee is ulong destination)
                    {
                        Write(", calling ");
                        WriteCall(null, destination, showSourceLines);
                    }
                    if (wrote)
                    {
                        WriteLine();
                    }
                    WriteExceptionContext(slot, returnAddress, showSourceLines);
                }
                if (ulong.MaxValue - slot < stride)
                {
                    break;
                }
                slot += stride;
            }
        }

        private unsafe ulong GetMethodDesc(ulong ip)
        {
            ClrDataAddress method = 0;
            return ip != 0 && _dac is not null && _dac.GetMethodDescPtrFromIP(AsDacAddress(ip), &method) == 0 ? method : 0;
        }

        private unsafe bool WriteCall(ulong? stack, ulong ip, bool showSourceLines)
        {
            ulong method = GetMethodDesc(ip);
            if (method == 0 && ManagedOnly)
            {
                return false;
            }
            if (stack is ulong sp)
            {
                Write($"{DacCommandHelpers.FormatDacAddress(sp, Memory.PointerSize, upperCase: true)} ");
                WriteInstructionPointer(ip);
                Write(" ");
            }
            if (method != 0)
            {
                Write("(MethodDesc ");
                Console.WriteDmlExec(Pointer(method), Dml ? $"!DumpMD /d {Pointer(method)}" : null, forceDml: DmlEnabled);
                DacpCodeHeaderData header = default;
                if (_dac!.GetCodeHeaderData(AsDacAddress(ip), &header) == 0)
                {
                    ulong start = AsTargetAddress(header.MethodStart);
                    if (ip >= start && ip - start <= header.MethodSize)
                    {
                        Write(ip == start ? " + 0" : $" + 0x{ip - start:x}");
                    }
                }
                Write(" ");
                if (GetMethodName(method) is string name)
                {
                    Write(name);
                }
                else
                {
                    WriteInstructionPointer(ip);
                }
                Write(")");
            }
            else if (TryGetStubName(ip, out string? stubName))
            {
                Write($"{Pointer(ip)} (stub for {stubName})");
            }
            else
            {
                WriteNativeCall(ip, showSourceLines);
            }
            return true;
        }

        private unsafe bool TryGetStubName(ulong ip, [NotNullWhen(true)] out string? name)
        {
            name = null;
            if (_dac is null || ip == 0 || _target.Architecture is not (Architecture.X86 or Architecture.X64))
            {
                return false;
            }
            ClrDataAddress method = AsDacAddress(ip);
            DacpMethodDescData data = default;
            if (_dac.GetMethodDescData(method, 0, &data, 0, null, null) != 0)
            {
                method = AsDacAddress(ip + 5);
                if (_dac.GetMethodDescData(method, 0, &data, 0, null, null) != 0)
                {
                    if (_target.Architecture != Architecture.X64)
                    {
                        return false;
                    }
                    AMD64Context context = new() { ContextFlags = AMD64Context.ContextControl | AMD64Context.ContextInteger, Rip = ip };
                    ClrDataAddress target = 0;
                    method = 0;
                    if (_dac.GetJumpThunkTarget(&context, &target, &method) != 0 || method == 0)
                    {
                        return false;
                    }
                }
            }
            name = GetMethodName(method);
            return name is not null;
        }

        private unsafe string? GetMethodName(ulong method)
        {
            Span<char> name = stackalloc char[2048];
            fixed (char* buffer = name)
            {
                return _dac!.GetMethodDescName(method, (uint)name.Length, buffer, null) == 0
                    ? DacCommandHelpers.ReadNullTerminatedString(name) : null;
            }
        }

        private void WriteNativeCall(ulong ip, bool showSourceLines)
        {
            if (TryWriteDbgEngNativeCall(ip, showSourceLines) ||
                TryWriteLldbNativeCall(ip, showSourceLines) ||
                TryWriteModuleSymbol(ip))
            {
                return;
            }
            WriteInstructionPointer(ip);
        }

        private unsafe bool TryWriteDbgEngNativeCall(ulong ip, bool showSourceLines)
        {
            if (_dbgEngSymbols is null)
            {
                return false;
            }

            Span<byte> text = stackalloc byte[1024];
            ulong address = AsDacAddress(ip);
            fixed (byte* buffer = text)
            {
                if (_dbgEngSymbols.GetNameByOffset(address, buffer, (uint)text.Length, out _, out ulong displacement) < 0 ||
                    text[0] == 0)
                {
                    return false;
                }

                Write(ReadText(text));
                if (displacement != 0)
                {
                    Write($" + 0x{displacement:x}");
                }
                if (showSourceLines &&
                    _dbgEngSymbols.GetLineByOffset(address, out uint line, buffer, (uint)text.Length, out _, out _) >= 0)
                {
                    Write($" [{ReadText(text)}:{line}]");
                }
                return true;
            }
        }

        private unsafe bool TryWriteLldbNativeCall(ulong ip, bool showSourceLines)
        {
            if (_lldbServices is null || !TryWriteModuleSymbol(ip))
            {
                return false;
            }
            if (showSourceLines)
            {
                Span<byte> text = stackalloc byte[1024];
                fixed (byte* buffer = text)
                {
                    if (_lldbServices.GetLineByOffset(AsDacAddress(ip), out uint line, buffer, (uint)text.Length, out _, out _) >= 0)
                    {
                        Write($" [{ReadText(text)}:{line}]");
                    }
                }
            }
            return true;
        }

        private bool TryWriteModuleSymbol(ulong ip)
        {
            IModule? module = Services.GetRequiredService<IModuleService>().GetModuleFromAddress(ip);
            IModuleSymbols? symbols = module?.Services.GetService<IModuleSymbols>();
            if (symbols is null || !symbols.TryGetSymbolName(ip, out string name, out ulong offset))
            {
                return false;
            }

            Write(offset != 0 ? $"{name} + 0x{offset:x}" : name);
            return true;
        }

        private void WriteExceptionContext(ulong slot, ulong ip, bool showSourceLines)
        {
            if (_dbgEngSymbols is null || _control is null || _target.OperatingSystem != OSPlatform.Windows ||
                _target.Architecture is not (Architecture.X86 or Architecture.X64))
            {
                return;
            }
            _exceptionReturns ??= FindExceptionDispatcherReturns();
            int index = Array.IndexOf(_exceptionReturns, ip);
            if (index < 0)
            {
                return;
            }

            ulong contextAddress;
            ulong exceptionAddress = 0;
            int contextSize;
            if (_target.Architecture == Architecture.X86)
            {
                contextSize = X86Context.Size;
                if (!Memory.ReadPointer(slot + (index == 1 ? 4UL : 8UL), out contextAddress))
                {
                    return;
                }
                if (index != 1)
                {
                    Memory.ReadPointer(slot + 4, out exceptionAddress);
                }
            }
            else
            {
                contextSize = AMD64Context.Size;
                contextAddress = slot + 8;
                if (index != 2)
                {
                    exceptionAddress = contextAddress + 0x4F0;
                }
            }
            Span<byte> context = stackalloc byte[contextSize];
            if (!Memory.ReadMemory(contextAddress, context, out int read) || read != context.Length ||
                !Threads.TryGetRegisterValue(context, Threads.StackPointerIndex, out ulong sp) ||
                !Threads.TryGetRegisterValue(context, Threads.InstructionPointerIndex, out ulong exceptionIp) ||
                !WriteCall(sp, exceptionIp, showSourceLines))
            {
                return;
            }
            Write(" ====> Exception ");
            if (exceptionAddress != 0 && Memory.ReadDword(exceptionAddress, out uint code))
            {
                WriteLine($"Code {code:x} cxr@{Pointer(contextAddress)} exr@{Pointer(exceptionAddress)}");
            }
            else
            {
                WriteLine($"cxr@{Pointer(contextAddress)}");
            }
        }

        private unsafe ulong[] FindExceptionDispatcherReturns()
        {
            ReadOnlySpan<byte> name = "ntdll!KiUserExceptionDispatcher\0"u8;
            ulong offset;
            fixed (byte* symbol = name)
            {
                if (_dbgEngSymbols!.GetOffsetByName(symbol, out offset) < 0 || offset == 0)
                {
                    return Array.Empty<ulong>();
                }
            }
            ulong[] result = new ulong[_target.Architecture == Architecture.X86 ? 3 : 4];
            int count = 0;
            Span<byte> text = stackalloc byte[256];
            fixed (byte* buffer = text)
            {
                for (int i = 0; i < 500 && count < result.Length; i++)
                {
                    Console.CancellationToken.ThrowIfCancellationRequested();
                    if (_control!.Disassemble(offset, 0, (IntPtr)buffer, (uint)text.Length, out _, out ulong nextOffset) < 0 ||
                        nextOffset <= offset)
                    {
                        break;
                    }
                    offset = nextOffset;
                    if (ReadText(text).Contains("call", StringComparison.Ordinal))
                    {
                        result[count++] = AsTargetAddress(offset);
                    }
                }
            }
            return result[..count];
        }

        private static string ReadText(ReadOnlySpan<byte> text)
        {
            int end = text.IndexOf((byte)0);
            return Encoding.Latin1.GetString(end >= 0 ? text[..end] : text);
        }

        private string Pointer(ulong address) => DacCommandHelpers.FormatDacAddress(address, Memory.PointerSize);

        private ulong AsDacAddress(ulong address) => ClrDataAddressHelpers.ToClrDataAddress(address, Memory.PointerSize);

        private ulong AsTargetAddress(ulong address) => ClrDataAddressHelpers.ToTargetAddress(address, Memory.PointerSize);

        private void WriteInstructionPointer(ulong ip) =>
            Console.WriteDmlExec(Pointer(ip), Dml && ip != 0 ? $"!U /d {Pointer(ip)}" : null, forceDml: DmlEnabled);
    }
}
