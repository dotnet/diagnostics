// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime;
using SOS.Hosting;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "clrstack", Help = "Provides a stack trace of managed code only.")]
    public sealed class ClrStackCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory, IThreadService threads, ManagedSourceLineService sourceLines, ISymbolService symbols)
        : SosDacCommandBase(services, runtime)
    {
        private const uint FrameDataRequest = 0xf0000000;
        // All four CLRDataSimpleFrameType flags, including RUNTIME_MANAGED_CODE (0x4).
        private const CLRDataStackWalkFlag AllFrameTypes = (CLRDataStackWalkFlag)0xf;
        private const int NameCapacity = 2048;

        [Option<bool>(Name = "-a", Help = "Display both parameters and locals.")]
        public bool All { get; set; }

        [Option<bool>(Name = "-p", Help = "Display parameters for each managed frame.")]
        public bool Parameters { get; set; }

        [Option<bool>(Name = "-l", Help = "Display local variables for each managed frame.")]
        public bool Locals { get; set; }

        [Option<bool>(Name = "-i", Help = "Use ICorDebug interfaces to walk the managed stack and inspect variables.")]
        public bool UseICorDebug { get; set; }

        [Option<bool>(Name = "-gc", Help = "Display GC references for each frame.")]
        public bool GCReferences { get; set; }

        [Option<bool>(Name = "-f", Help = "Display full stacks including native frames.")]
        public bool Full { get; set; }

        [Option<bool>(Name = "-r", Help = "Display register values for each frame.")]
        public bool Registers { get; set; }

        [Option<bool>(Name = "-all", Help = "Display stacks for all managed threads.")]
        public bool AllThreads { get; set; }

        [Option<bool>(Name = "-n", Help = "Suppress source line information.")]
        public bool SuppressSourceLines { get; set; }

        [Option<uint>(Name = "-c", Help = "Limit the number of frames printed per thread. Zero means no limit.")]
        public uint FrameCount { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Display debugger markup and links.")]
        public bool DmlEnabled { get; set; }

        [Argument<string[]>(Name = "arguments", Help = "Optional variable name and/or frame index for -i.")]
        public string[]? Arguments { get; set; }

        public override void Invoke()
        {
            bool showParams = Parameters || All;
            bool showLocals = Locals || All;
            if ((showParams || showLocals) && WarnIfMinidumpSafeMode())
            {
                return;
            }

            if (UseICorDebug)
            {
                InvokeICorDebug(showParams, showLocals);
                return;
            }

            CheckDacLayoutVersion();
            if (Dac is not IXCLRDataProcess process)
            {
                throw new DiagnosticsException("Unable to acquire IXCLRDataProcess.");
            }

            (int size, uint flags) = GetStackContext(target.Architecture);
            byte[] context = new byte[size];
            bool dml = UseDml(target.Host.HostType, DmlEnabled);
            bool suppressLines = SuppressSourceLines || !sourceLines.SourceLinesEnabled;
            if (AllThreads)
            {
                DacThreadStore store = new(Dac, memory, Console.CancellationToken);
                foreach ((_, DacpThreadData thread) in store.Enumerate(store.Read().firstThread))
                {
                    if (thread.osThreadId != 0)
                    {
                        WriteLine($"OS Thread Id: 0x{thread.osThreadId:x}");
                        WriteStack(process, unchecked((uint)thread.osThreadId), context, flags, showParams, showLocals, suppressLines, dml);
                    }
                }
            }
            else
            {
                IThread thread = Services.GetRequiredService<IContextService>().GetCurrentThread() ??
                    throw new DiagnosticsException("No current thread.");
                WriteLine($"OS Thread Id: 0x{thread.ThreadId:x} ({thread.ThreadIndex})");
                WriteStack(process, thread.ThreadId, context, flags, showParams, showLocals, suppressLines, dml);
            }
        }

        private void InvokeICorDebug(bool showParams, bool showLocals)
        {
            string? varToExpand = null;
            int onlyShowFrame = -1;
            if (Arguments is { Length: > 0 })
            {
                string first = Arguments[0];
                if (Arguments.Length == 1 && IsAllDigits(first) && int.TryParse(first, out int parsedFrame))
                {
                    onlyShowFrame = parsedFrame;
                }
                else
                {
                    varToExpand = first;
                    if (Arguments.Length > 1 && int.TryParse(Arguments[1], out int frameIdx))
                    {
                        onlyShowFrame = frameIdx;
                    }
                }
            }

            if (!string.IsNullOrEmpty(varToExpand))
            {
                showParams = showLocals = true;
            }

            IThread thread = Services.GetRequiredService<IContextService>().GetCurrentThread() ??
                throw new DiagnosticsException("No current thread.");
            (int size, uint flags) = GetStackContext(target.Architecture);
            bool dml = UseDml(target.Host.HostType, DmlEnabled);
            ClrStackICorDebug icorDebug = new(Services, Console, Runtime, target, memory, threads, symbols, dml, showParams, showLocals, varToExpand, onlyShowFrame);
            icorDebug.WriteStack(thread.ThreadId, size, flags, FrameCount);
        }

        private static bool IsAllDigits(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            foreach (char c in text)
            {
                if (!char.IsAsciiDigit(c))
                {
                    return false;
                }
            }
            return true;
        }

        private unsafe void WriteStack(
            IXCLRDataProcess process,
            uint threadId,
            byte[] context,
            uint flags,
            bool showParams,
            bool showLocals,
            bool suppressLines,
            bool dml)
        {
            DacComNullableByRef<IXCLRDataTask> taskRef = new(isNullRef: false);
            int hr = process.GetTaskByOSThreadID(threadId, taskRef);
            if (hr != 0 || taskRef.Interface is not IXCLRDataTask task)
            {
                string prefix = target.Host.HostType == HostType.DbgEng ? "!" : "";
                WriteLine("Unable to walk the managed stack. The current thread is likely not a ");
                WriteLine($"managed thread. You can run {prefix}clrthreads to get a list of managed threads in");
                WriteLine("the process");
                return;
            }

            DacComNullableByRef<IXCLRDataStackWalk> walkRef = new(isNullRef: false);
            hr = task.CreateStackWalk(AllFrameTypes, walkRef);
            if (hr != 0 || walkRef.Interface is not IXCLRDataStackWalk walk)
            {
                WriteLine($"Failed to create stack walk: {hr:x}");
                return;
            }

            IStack? nativeStack = null;
            int nativeIndex = 0;
            if (Full)
            {
                IThreadStackTraceService? stackTrace = Services.GetService<IThreadStackTraceService>();
                nativeStack = stackTrace?.GetDebuggerStackTrace(threadId, 1000);
                if (nativeStack is null)
                {
                    WriteLine("Failed to get native stack frames: 80004002");
                    return;
                }
            }

            SOSStackRefData[] gcRefs = [];
            SOSStackRefError[] gcErrors = [];
            if (GCReferences)
            {
                (gcRefs, gcErrors) = ClrStackDacHelpers.ReadGCRefs(Console, Dac, threadId);
            }

            int width = memory.PointerSize * 2;
            string column2Indent = new(' ', width * 2 + 2);
            bool upperCasePointers = target.OperatingSystem == OSPlatform.Windows;
            char pathSeparator = target.OperatingSystem == OSPlatform.Windows ? '\\' : '/';
            WriteLine($"{"Child SP".PadLeft(width)} {"IP".PadLeft(width)} Call Site");
            bool adjustReturnAddress = false;
            uint printed = 0;
            Span<char> name = stackalloc char[NameCapacity];
            do
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                int contextResult = walk.GetContext(flags, (uint)context.Length, null, context);
                if (contextResult == 0 &&
                    threads.TryGetRegisterValue(context, threads.InstructionPointerIndex, out ulong ip) &&
                    threads.TryGetRegisterValue(context, threads.StackPointerIndex, out ulong sp))
                {
                    if (target.Architecture == Architecture.Arm)
                    {
                        ip &= ~1UL;
                    }

                    ClrDataAddress frame = default;
                    bool internalFrame = walk.Request(FrameDataRequest, 0, null, (uint)sizeof(ClrDataAddress), (byte*)&frame) >= 0 && frame != 0;
                    if (internalFrame)
                    {
                        sp = AsTargetAddress(frame);
                    }

                    if (nativeStack is not null)
                    {
                        while (nativeIndex < nativeStack.FrameCount && nativeStack.GetStackFrame(nativeIndex).StackPointer <= sp)
                        {
                            IStackFrame nativeFrame = nativeStack.GetStackFrame(nativeIndex++);
                            if (nativeFrame.StackPointer != sp)
                            {
                                ClrStackDacHelpers.WriteNativeStackFrame(Console, Services, memory, nativeFrame.StackPointer, nativeFrame.InstructionPointer, suppressLines);
                            }
                        }
                    }

                    Console.Write($"{FormatDacAddress(sp, memory.PointerSize, upperCase: true)} ");
                    if (internalFrame)
                    {
                        Console.Write(Full ? new string(' ', width) : FormatDacAddress(ip, memory.PointerSize, upperCase: false));
                        Console.Write(" ");
                        WriteLine(GetInternalFrameName(walk, frame, pathSeparator, name));

                        if (GCReferences)
                        {
                            ClrDataAddress dacSp = AsDacAddress(sp);
                            foreach (SOSStackRefData stackRef in gcRefs)
                            {
                                if (stackRef.Source == dacSp)
                                {
                                    ClrStackDacHelpers.WriteGCRef(Console, Dac, memory, in stackRef, column2Indent, dml);
                                }
                            }
                            foreach (SOSStackRefError error in gcErrors)
                            {
                                if (error.Source == dacSp)
                                {
                                    WriteLine($"{column2Indent}Failed to enumerate GC references.");
                                }
                            }
                        }
                    }
                    else
                    {
                        string ipText = FormatDacAddress(ip, memory.PointerSize, upperCase: true);
                        Console.WriteDmlExec(ipText, dml ? $"!U /d {ipText.ToLowerInvariant()}" : null, forceDml: dml);
                        Console.Write(" ");
                        WriteLine(GetManagedFrameName(ip, adjustReturnAddress, suppressLines, pathSeparator, name));

                        if (GCReferences)
                        {
                            ClrDataAddress dacIp = AsDacAddress(ip);
                            ClrDataAddress dacSp = AsDacAddress(sp);
                            foreach (SOSStackRefData stackRef in gcRefs)
                            {
                                if (stackRef.Source == dacIp && stackRef.StackPointer == dacSp)
                                {
                                    ClrStackDacHelpers.WriteGCRef(Console, Dac, memory, in stackRef, column2Indent, dml);
                                }
                            }
                            foreach (SOSStackRefError error in gcErrors)
                            {
                                if (error.Source == dacSp)
                                {
                                    WriteLine($"{column2Indent}Failed to enumerate GC references.");
                                }
                            }
                        }

                        if (showParams || showLocals)
                        {
                            ClrStackDacHelpers.WriteArgsAndLocals(Console, walk, showParams, showLocals, memory.PointerSize, upperCasePointers, dml);
                        }
                    }

                    adjustReturnAddress = true;
                    printed++;
                }
                else if (contextResult != 1)
                {
                    WriteLine(contextResult < 0 ? $"GetFrameContext failed: {contextResult:x}" : "Unable to read IP and SP from the frame context.");
                }

                if (Registers && contextResult == 0)
                {
                    ClrStackDacHelpers.WriteRegisters(Console, target.Architecture, context);
                }

                if (printed == FrameCount && FrameCount != 0)
                {
                    break;
                }
                hr = walk.Next();
            } while (hr == 0);

            if (hr < 0)
            {
                WriteLine("<failed>");
                WriteLine("Stack Walk failed. Reported stack incomplete.");
            }

            if (nativeStack is not null)
            {
                while (nativeIndex < nativeStack.FrameCount && (FrameCount == 0 || printed < FrameCount))
                {
                    IStackFrame nativeFrame = nativeStack.GetStackFrame(nativeIndex++);
                    ClrStackDacHelpers.WriteNativeStackFrame(Console, Services, memory, nativeFrame.StackPointer, nativeFrame.InstructionPointer, suppressLines);
                    printed++;
                }
            }
        }

        private unsafe string GetManagedFrameName(ulong ip, bool adjustReturnAddress, bool suppressLines, char pathSeparator, Span<char> name)
        {
            ClrDataAddress method = default;
            if (Dac.GetMethodDescPtrFromIP(AsDacAddress(ip), &method) < 0)
            {
                return "<unknown>";
            }

            string? methodName = GetMethodName(Dac, method, name);
            string result;
            if (methodName is not null)
            {
                result = Full ? ClrStackDacHelpers.GetAssemblyPrefix(Dac, method, pathSeparator) + methodName : methodName;
                if (Full)
                {
                    DacpMethodDescData mdData = default;
                    if (Dac.GetMethodDescData(method, 0, &mdData, 0, null, null) >= 0)
                    {
                        ulong disp = ip - AsTargetAddress(mdData.NativeCodeAddr);
                        if (disp != 0)
                        {
                            result = $"{result} + {disp}";
                        }
                    }
                }
            }
            else
            {
                result = "<unknown method>";
            }

            return !suppressLines && (adjustReturnAddress
                ? sourceLines.TryGetSourceLineForReturnAddress(ip, out string? file, out int line)
                : sourceLines.TryGetSourceLine(ip, out file, out line))
                ? $"{result} [{file} @ {line}]"
                : result;
        }

        private unsafe string GetInternalFrameName(IXCLRDataStackWalk walk, ClrDataAddress frame, char pathSeparator, Span<char> name)
        {
            string frameName = "Frame";
            if (memory.ReadPointer(AsTargetAddress(frame), out ulong vtable))
            {
                fixed (char* buffer = name)
                {
                    if (Dac.GetFrameName(AsDacAddress(vtable), (uint)name.Length, buffer, null) >= 0)
                    {
                        frameName = ReadNullTerminatedString(name);
                    }
                }
            }

            ClrDataAddress method = default;
            string methodName = "";
            if (Dac.GetMethodDescPtrFromFrame(frame, &method) >= 0)
            {
                string? resolved = GetMethodName(Dac, method, name);
                methodName = resolved is not null
                    ? (Full ? ClrStackDacHelpers.GetAssemblyPrefix(Dac, method, pathSeparator) + resolved : resolved)
                    : "<unknown method>";
            }
            else
            {
                DacComNullableByRef<IXCLRDataFrame> frameRef = new(isNullRef: false);
                DacComNullableByRef<IXCLRDataMethodInstance> methodRef = new(isNullRef: false);
                if (walk.GetFrame(frameRef) >= 0 && frameRef.Interface is IXCLRDataFrame dataFrame &&
                    dataFrame.GetMethodInstance(methodRef) >= 0 && methodRef.Interface is IXCLRDataMethodInstance instance)
                {
                    fixed (char* buffer = name)
                    {
                        if (instance.GetName(0, (uint)name.Length, null, buffer) == 0)
                        {
                            methodName = ReadNullTerminatedString(name);
                        }
                    }
                }
            }
            return $"[{frameName}: {FormatDacAddress(frame, memory.PointerSize)}] {methodName}";
        }

        private static (int Size, uint Flags) GetStackContext(Architecture architecture) => architecture switch
        {
            Architecture.X86 => (X86Context.Size, X86Context.ContextControl | X86Context.ContextInteger | X86Context.ContextFloatingPoint),
            Architecture.X64 => (AMD64Context.Size, AMD64Context.ContextControl | AMD64Context.ContextInteger | AMD64Context.ContextFloatingPoint),
            Architecture.Arm => (ArmContext.Size, ArmContext.ContextControl | ArmContext.ContextInteger | ArmContext.ContextFloatingPoint),
            Architecture.Arm64 => (Arm64Context.Size, Arm64Context.ContextControl | Arm64Context.ContextInteger | Arm64Context.ContextFloatingPoint),
            (Architecture)6 /* LoongArch64 */ => (LoongArch64Context.Size, LoongArch64Context.ContextControl | LoongArch64Context.ContextInteger | LoongArch64Context.ContextFloatingPoint),
            (Architecture)9 /* RiscV64 */ => (RiscV64Context.Size, RiscV64Context.ContextControl | RiscV64Context.ContextInteger | RiscV64Context.ContextFloatingPoint),
            _ => throw new PlatformNotSupportedException($"Unsupported architecture: {architecture}"),
        };
    }
}
