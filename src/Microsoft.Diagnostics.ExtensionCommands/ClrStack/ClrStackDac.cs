// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.CompilerServices;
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
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed unsafe class ClrStackDac(
    IServiceProvider services,
    IConsoleService console,
    ISOSDacInterface dac,
    ITarget target,
    IMemoryService memory,
    IThreadService threads,
    ManagedSourceLineService sourceLines,
    bool full,
    bool registers,
    bool gcReferences,
    bool showParams,
    bool showLocals,
    bool suppressLines,
    bool dml,
    bool forceDml,
    uint frameCount)
{
    private const uint FrameDataRequest = 0xf0000000;
    // All four CLRDataSimpleFrameType flags, including RUNTIME_MANAGED_CODE (0x4).
    private const CLRDataStackWalkFlag AllFrameTypes = (CLRDataStackWalkFlag)0xf;
    private const uint ClrDataVlocRegister = 1;
    private const int ErrorBufferOverflow = 111;
    private const uint SosRefInterior = 1;
    private const uint SosRefPinned = 2;
    private const int NameCapacity = 2048;

    private ulong AsDacAddress(ulong address) => ToClrDataAddress(address, memory.PointerSize);

    private ulong AsTargetAddress(ulong address) => ToTargetAddress(address, memory.PointerSize);

    public void WriteStack(IXCLRDataProcess process, uint threadId, byte[] context, uint flags)
    {
        DacComNullableByRef<IXCLRDataTask> taskRef = new(isNullRef: false);
        int hr = process.GetTaskByOSThreadID(threadId, taskRef);
        if (hr != 0 || taskRef.Interface is not IXCLRDataTask task)
        {
            string prefix = target.Host.HostType == HostType.DbgEng ? "!" : "";
            console.WriteLine("Unable to walk the managed stack. The current thread is likely not a ");
            console.WriteLine($"managed thread. You can run {prefix}clrthreads to get a list of managed threads in");
            console.WriteLine("the process");
            return;
        }

        DacComNullableByRef<IXCLRDataStackWalk> walkRef = new(isNullRef: false);
        hr = task.CreateStackWalk(AllFrameTypes, walkRef);
        if (hr != 0 || walkRef.Interface is not IXCLRDataStackWalk walk)
        {
            console.WriteLine($"Failed to create stack walk: {hr:x}");
            return;
        }

        IStack? nativeStack = null;
        int nativeIndex = 0;
        if (full)
        {
            IThreadStackTraceService? stackTrace = services.GetService<IThreadStackTraceService>();
            if (stackTrace is not null)
            {
                nativeStack = stackTrace.GetDebuggerStackTrace(threadId, 1000);
                if (nativeStack is null)
                {
                    console.WriteLine("Failed to get native stack frames: 80004002");
                    return;
                }
            }
        }

        SOSStackRefData[] gcRefs = [];
        SOSStackRefError[] gcErrors = [];
        if (gcReferences)
        {
            (gcRefs, gcErrors) = ReadGCRefs(threadId);
        }

        int width = memory.PointerSize * 2;
        string column2Indent = new(' ', width * 2 + 2);
        bool upperCasePointers = target.OperatingSystem == OSPlatform.Windows;
        char pathSeparator = target.OperatingSystem == OSPlatform.Windows ? '\\' : '/';
        console.WriteLine($"{"Child SP".PadLeft(width)} {"IP".PadLeft(width)} Call Site");
        bool adjustReturnAddress = false;
        uint printed = 0;
        Span<char> name = stackalloc char[NameCapacity];
        do
        {
            console.CancellationToken.ThrowIfCancellationRequested();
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
                            WriteNativeStackFrame(nativeFrame.StackPointer, nativeFrame.InstructionPointer);
                        }
                    }
                }

                console.Write($"{FormatDacAddress(sp, memory.PointerSize, upperCase: true)} ");
                if (internalFrame)
                {
                    console.Write(full ? new string(' ', width) : FormatDacAddress(ip, memory.PointerSize, upperCase: false));
                    console.Write(" ");
                    console.WriteLine(GetInternalFrameName(walk, frame, pathSeparator, name));

                    if (gcReferences)
                    {
                        ClrDataAddress dacSp = AsDacAddress(sp);
                        foreach (SOSStackRefData stackRef in gcRefs)
                        {
                            if (stackRef.Source == dacSp)
                            {
                                WriteGCRef(in stackRef, column2Indent);
                            }
                        }
                        foreach (SOSStackRefError error in gcErrors)
                        {
                            if (error.Source == dacSp)
                            {
                                console.WriteLine($"{column2Indent}Failed to enumerate GC references.");
                            }
                        }
                    }
                }
                else
                {
                    string ipText = FormatDacAddress(ip, memory.PointerSize, upperCase: true);
                    console.WriteDmlExec(ipText, dml && ip != 0 ? $"!U /d {ipText.ToLowerInvariant()}" : null, forceDml: forceDml);
                    console.Write(" ");
                    console.WriteLine(GetManagedFrameName(ip, adjustReturnAddress, pathSeparator));

                    if (gcReferences)
                    {
                        ClrDataAddress dacIp = AsDacAddress(ip);
                        ClrDataAddress dacSp = AsDacAddress(sp);
                        foreach (SOSStackRefData stackRef in gcRefs)
                        {
                            if (stackRef.Source == dacIp && stackRef.StackPointer == dacSp)
                            {
                                WriteGCRef(in stackRef, column2Indent);
                            }
                        }
                        foreach (SOSStackRefError error in gcErrors)
                        {
                            if (error.Source == dacSp)
                            {
                                console.WriteLine($"{column2Indent}Failed to enumerate GC references.");
                            }
                        }
                    }

                    if (showParams || showLocals)
                    {
                        WriteArgsAndLocals(walk, upperCasePointers);
                    }
                }

                adjustReturnAddress = true;
                printed++;
            }
            else if (contextResult != 1)
            {
                console.WriteLine(contextResult < 0 ? $"GetFrameContext failed: {contextResult:x}" : "Unable to read IP and SP from the frame context.");
            }

            if (registers && contextResult == 0)
            {
                WriteRegisters(context);
            }

            if (printed == frameCount && frameCount != 0)
            {
                break;
            }
            hr = walk.Next();
        } while (hr == 0);

        if (hr < 0)
        {
            console.WriteLine("<failed>");
            console.WriteLine("Stack Walk failed. Reported stack incomplete.");
        }

        if (nativeStack is not null)
        {
            while (nativeIndex < nativeStack.FrameCount && (frameCount == 0 || printed < frameCount))
            {
                IStackFrame nativeFrame = nativeStack.GetStackFrame(nativeIndex++);
                WriteNativeStackFrame(nativeFrame.StackPointer, nativeFrame.InstructionPointer);
                printed++;
            }
        }
    }

    private string GetManagedFrameName(ulong ip, bool adjustReturnAddress, char pathSeparator)
    {
        ClrDataAddress method = default;
        if (dac.GetMethodDescPtrFromIP(AsDacAddress(ip), &method) < 0)
        {
            return "<unknown>";
        }

        string? methodName = dac.GetMethodName(method);
        string result;
        if (methodName is not null)
        {
            result = full ? GetAssemblyPrefix(method, pathSeparator) + methodName : methodName;
            if (full)
            {
                DacpMethodDescData mdData = default;
                if (dac.GetMethodDescData(method, 0, &mdData, 0, null, null) >= 0)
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

    private string GetInternalFrameName(IXCLRDataStackWalk walk, ClrDataAddress frame, char pathSeparator, Span<char> name)
    {
        string frameName = "Frame";
        if (memory.ReadPointer(AsTargetAddress(frame), out ulong vtable))
        {
            fixed (char* buffer = name)
            {
                if (dac.GetFrameName(AsDacAddress(vtable), (uint)name.Length, buffer, null) >= 0)
                {
                    frameName = ReadNullTerminatedString(name);
                }
            }
        }

        ClrDataAddress method = default;
        string methodName = "";
        if (dac.GetMethodDescPtrFromFrame(frame, &method) >= 0)
        {
            string? resolved = dac.GetMethodName(method);
            methodName = resolved is not null
                ? (full ? GetAssemblyPrefix(method, pathSeparator) + resolved : resolved)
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

    private void WriteRegisters(ReadOnlySpan<byte> context)
    {
        switch (target.Architecture)
        {
            case Architecture.X64:
                {
                    ref readonly AMD64Context ctx = ref MemoryMarshal.AsRef<AMD64Context>(context);
                    console.WriteLine($"    rsp={ctx.Rsp:x16} rbp={ctx.Rbp:x16} rip={ctx.Rip:x16}");
                    console.WriteLine($"    rax={ctx.Rax:x16} rbx={ctx.Rbx:x16} rcx={ctx.Rcx:x16}");
                    console.WriteLine($"    rdx={ctx.Rdx:x16} rsi={ctx.Rsi:x16} rdi={ctx.Rdi:x16}");
                    console.WriteLine($"     r8={ctx.R8:x16}  r9={ctx.R9:x16} r10={ctx.R10:x16}");
                    console.WriteLine($"    r11={ctx.R11:x16} r12={ctx.R12:x16} r13={ctx.R13:x16}");
                    console.WriteLine($"    r14={ctx.R14:x16} r15={ctx.R15:x16}");
                    break;
                }
            case Architecture.X86:
                {
                    ref readonly X86Context ctx = ref MemoryMarshal.AsRef<X86Context>(context);
                    console.WriteLine($"    esp={ctx.Esp:x8} ebp={ctx.Ebp:x8} eip={ctx.Eip:x8}");
                    console.WriteLine($"    eax={ctx.Eax:x8} ebx={ctx.Ebx:x8} ecx={ctx.Ecx:x8}");
                    console.WriteLine($"    edx={ctx.Edx:x8} esi={ctx.Esi:x8} edi={ctx.Edi:x8}");
                    break;
                }
            case Architecture.Arm:
                {
                    ref readonly ArmContext ctx = ref MemoryMarshal.AsRef<ArmContext>(context);
                    console.WriteLine($"     r0={ctx.R0:x8}  r1={ctx.R1:x8}  r2={ctx.R2:x8}");
                    console.WriteLine($"     r3={ctx.R3:x8}  r4={ctx.R4:x8}  r5={ctx.R5:x8}");
                    console.WriteLine($"     r6={ctx.R6:x8}  r7={ctx.R7:x8}  r8={ctx.R8:x8}");
                    console.WriteLine($"     r9={ctx.R9:x8} r10={ctx.R10:x8} r11={ctx.R11:x8}");
                    console.WriteLine($"    r12={ctx.R12:x8}");
                    console.WriteLine($"     sp={ctx.Sp:x8}  lr={ctx.Lr:x8}  pc={ctx.Pc:x8}");
                    console.WriteLine($"    cpsr={ctx.Cpsr:x8} fpscr={ctx.Fpscr:x8}");
                    break;
                }
            case Architecture.Arm64:
                {
                    ref readonly Arm64Context ctx = ref MemoryMarshal.AsRef<Arm64Context>(context);
                    ReadOnlySpan<ulong> x = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in ctx.X0), 29);
                    StringBuilder line = new("   ");
                    for (int i = 0; i < 29; i++)
                    {
                        if (i < 10)
                        {
                            line.Append(' ');
                        }
                        line.Append($" x{i}={x[i]:x16}");
                        if (i % 3 == 2)
                        {
                            console.WriteLine(line.ToString());
                            line.Clear();
                            line.Append("   ");
                        }
                    }
                    line.Append($"  fp={ctx.Fp:x16}");
                    console.WriteLine(line.ToString());
                    console.WriteLine($"     lr={ctx.Lr:x16}  sp={ctx.Sp:x16}  pc={ctx.Pc:x16}");
                    console.WriteLine($"           cpsr={ctx.Cpsr:x8}        fpcr={ctx.Fpcr:x8}        fpsr={ctx.Fpsr:x8}");
                    break;
                }
            case (Architecture)9 /* RiscV64 */:
                {
                    ref readonly RiscV64Context ctx = ref MemoryMarshal.AsRef<RiscV64Context>(context);
                    console.WriteLine($"     r0={ctx.R0:x16}  ra={ctx.Ra:x16}  sp={ctx.Sp:x16}");
                    console.WriteLine($"     gp={ctx.Gp:x16}  tp={ctx.Tp:x16}  t0={ctx.T0:x16}");
                    console.WriteLine($"     t1={ctx.T1:x16}  t2={ctx.T2:x16}  fp={ctx.Fp:x16}");
                    console.WriteLine($"     s1={ctx.S1:x16}  a0={ctx.A0:x16}  a1={ctx.A1:x16}");
                    console.WriteLine($"     a2={ctx.A2:x16}  a3={ctx.A3:x16}  a4={ctx.A4:x16}");
                    console.WriteLine($"     a5={ctx.A5:x16}  a6={ctx.A6:x16}  a7={ctx.A7:x16}");
                    console.WriteLine($"     s2={ctx.S2:x16}  s3={ctx.S3:x16}  s4={ctx.S4:x16}");
                    console.WriteLine($"     s5={ctx.S5:x16}  s6={ctx.S6:x16}  s7={ctx.S7:x16}");
                    console.WriteLine($"     s8={ctx.S8:x16}  s9={ctx.S9:x16} s10={ctx.S10:x16}");
                    console.WriteLine($"    s11={ctx.S11:x16}  t3={ctx.T3:x16}  t4={ctx.T4:x16}");
                    console.WriteLine($"     t5={ctx.T5:x16}  t6={ctx.T6:x16}  pc={ctx.Pc:x16}");
                    break;
                }
            case (Architecture)6 /* LoongArch64 */:
                {
                    ref readonly LoongArch64Context ctx = ref MemoryMarshal.AsRef<LoongArch64Context>(context);
                    console.WriteLine($"     r0={ctx.R0:x16}  ra={ctx.Ra:x16}  tp={ctx.Tp:x16}");
                    console.WriteLine($"     sp={ctx.Sp:x16}  a0={ctx.A0:x16}  a1={ctx.A1:x16}");
                    console.WriteLine($"     a2={ctx.A2:x16}  a3={ctx.A3:x16}  a4={ctx.A4:x16}");
                    console.WriteLine($"     a5={ctx.A5:x16}  a6={ctx.A6:x16}  a7={ctx.A7:x16}");
                    console.WriteLine($"     t0={ctx.T0:x16}  t1={ctx.T1:x16}  t2={ctx.T2:x16}");
                    console.WriteLine($"     t3={ctx.T3:x16}  t4={ctx.T4:x16}  t5={ctx.T5:x16}");
                    console.WriteLine($"     t6={ctx.T6:x16}  t7={ctx.T7:x16}  t8={ctx.T8:x16}");
                    console.WriteLine($"     x0={ctx.X0:x16}  fp={ctx.Fp:x16}  s0={ctx.S0:x16}");
                    console.WriteLine($"     s1={ctx.S1:x16}  s2={ctx.S2:x16}  s3={ctx.S3:x16}");
                    console.WriteLine($"     s4={ctx.S4:x16}  s5={ctx.S5:x16}  s6={ctx.S6:x16}");
                    console.WriteLine($"     s7={ctx.S7:x16}  s8={ctx.S8:x16}  pc={ctx.Pc:x16}");
                    break;
                }
            default:
                console.WriteLine("Can't display register values for this platform");
                break;
        }
    }

    private void WriteArgsAndLocals(IXCLRDataStackWalk walk, bool upperCasePointers)
    {
        DacComNullableByRef<IXCLRDataFrame> frameRef = new(isNullRef: false);
        int hr = walk.GetFrame(frameRef);
        if (hr >= 0 && frameRef.Interface is IXCLRDataFrame frame)
        {
            if (showParams)
            {
                uint argCount = 0;
                if (frame.GetNumArguments(&argCount) >= 0)
                {
                    WriteArgs(frame, argCount, upperCasePointers);
                }
            }
            if (showLocals)
            {
                uint localCount = 0;
                if (frame.GetNumLocalVariables(&localCount) >= 0)
                {
                    WriteLocals(frame, localCount, upperCasePointers);
                }
            }
        }
        console.WriteLine();
    }

    private void WriteArgs(IXCLRDataFrame frame, uint argCount, bool upperCasePointers)
    {
        Span<char> nameBuffer = stackalloc char[NameCapacity];
        for (uint i = 0; i < argCount; i++)
        {
            if (i == 0)
            {
                console.WriteLine("    PARAMETERS:");
            }

            DacComNullableByRef<IXCLRDataValue> valRef = new(isNullRef: false);
            uint nameLen = 0;
            nameBuffer[0] = '\0';
            int hr;
            fixed (char* ptr = nameBuffer)
            {
                hr = frame.GetArgumentByIndex(i, valRef, (uint)nameBuffer.Length, &nameLen, ptr);
            }
            if (hr < 0 || valRef.Interface is not IXCLRDataValue val)
            {
                return;
            }

            console.Write("        ");
            string argName = ReadNullTerminatedString(nameBuffer);
            if (argName.Length > 0)
            {
                console.Write($"{argName} ");
            }

            bool printedLocation = false;
            uint numLocs = 0;
            uint locFlags = 0;
            ClrDataAddress addr = default;
            if (val.GetNumLocations(&numLocs) >= 0 && numLocs == 1 &&
                val.GetLocationByIndex(0, &locFlags, &addr) >= 0)
            {
                if (locFlags == ClrDataVlocRegister)
                {
                    console.Write("(<CLR reg>) ");
                }
                else
                {
                    console.Write($"(0x{FormatDacAddress(addr, memory.PointerSize, upperCase: upperCasePointers)}) ");
                }
                printedLocation = true;
            }

            if (argName.Length > 0 || printedLocation)
            {
                console.Write("= ");
            }

            WriteDataValue(val, upperCasePointers);
        }
    }

    private void WriteLocals(IXCLRDataFrame frame, uint localCount, bool upperCasePointers)
    {
        Span<char> nameBuffer = stackalloc char[NameCapacity];
        for (uint i = 0; i < localCount; i++)
        {
            if (i == 0)
            {
                console.WriteLine("    LOCALS:");
            }

            console.Write("        ");
            DacComNullableByRef<IXCLRDataValue> valRef = new(isNullRef: false);
            int hr;
            fixed (char* ptr = nameBuffer)
            {
                hr = frame.GetLocalVariableByIndex(i, valRef, (uint)nameBuffer.Length, null, ptr);
            }
            if (hr < 0 || valRef.Interface is not IXCLRDataValue val)
            {
                return;
            }

            uint numLocs = 0;
            if (val.GetNumLocations(&numLocs) >= 0 && numLocs == 1)
            {
                uint locFlags = 0;
                ClrDataAddress addr = default;
                if (val.GetLocationByIndex(0, &locFlags, &addr) >= 0)
                {
                    if (locFlags == ClrDataVlocRegister)
                    {
                        console.Write("<CLR reg> ");
                    }
                    else
                    {
                        console.Write($"0x{FormatDacAddress(addr, memory.PointerSize, upperCase: upperCasePointers)} ");
                    }
                }
                console.Write("= ");
            }

            WriteDataValue(val, upperCasePointers);
        }
    }

    private void WriteDataValue(IXCLRDataValue val, bool upperCasePointers)
    {
        uint size = 0;
        int hr = val.GetBytes(0, &size, null);
        if ((hr & 0xFFFF) != ErrorBufferOverflow)
        {
            console.WriteLine("<no data>");
            return;
        }

        byte[] bytes = new byte[size + 1];
        fixed (byte* ptr = bytes)
        {
            hr = val.GetBytes(size, &size, ptr);
        }
        if (hr < 0)
        {
            console.WriteLine("<unable to retrieve data>");
            return;
        }

        ulong outVar = size switch
        {
            1 => bytes[0],
            2 => BitConverter.ToUInt16(bytes, 0),
            4 => BitConverter.ToUInt32(bytes, 0),
            8 => BitConverter.ToUInt64(bytes, 0),
            _ => 0,
        };

        if (outVar != 0)
        {
            string hex = FormatDacAddress(outVar, memory.PointerSize, upperCase: false);
            console.Write("0x");
            console.WriteDmlExec(hex, dml ? $"!DumpObj /d {hex}" : null, forceDml: forceDml);
            console.WriteLine();
        }
        else
        {
            console.WriteLine($"0x{FormatDacAddress(0, memory.PointerSize, upperCase: upperCasePointers)}");
        }
    }

    private (SOSStackRefData[] Refs, SOSStackRefError[] Errors) ReadGCRefs(uint threadId)
    {
        DacComNullableByRef<ISOSStackRefEnum> enumRef = new(isNullRef: false);
        uint count = 0;
        if (dac.GetStackReferences(unchecked((int)threadId), enumRef) < 0 ||
            enumRef.Interface is not ISOSStackRefEnum stackRefs ||
            stackRefs.GetCount(&count) < 0)
        {
            console.WriteLine("Failed to enumerate GC references.");
            return ([], []);
        }

        SOSStackRefData[] refs = count > 0 ? new SOSStackRefData[count] : [];
        if (count > 0)
        {
            uint fetched = 0;
            if (stackRefs.Next(count, refs, &fetched) < 0)
            {
                console.WriteLine("Failed to enumerate GC references.");
                return ([], []);
            }
            if (fetched < count)
            {
                Array.Resize(ref refs, (int)fetched);
            }
        }

        SOSStackRefError[] errors = [];
        DacComNullableByRef<ISOSStackRefErrorEnum> errEnumRef = new(isNullRef: false);
        if (stackRefs.EnumerateErrors(errEnumRef) < 0 || errEnumRef.Interface is not ISOSStackRefErrorEnum errEnum)
        {
            console.WriteLine("Failed to enumerate GC reference errors.");
            return (refs, errors);
        }

        uint errCount = 0;
        if (errEnum.GetCount(&errCount) >= 0 && errCount > 0)
        {
            errors = new SOSStackRefError[errCount];
            uint fetched = 0;
            if (errEnum.Next(errCount, errors, &fetched) < 0)
            {
                return (refs, []);
            }
            if (fetched < errCount)
            {
                Array.Resize(ref errors, (int)fetched);
            }
        }

        return (refs, errors);
    }

    private void WriteGCRef(in SOSStackRefData stackRef, string columnPrefix)
    {
        console.Write(columnPrefix);
        if (stackRef.HasRegisterInformation != 0)
        {
            Span<char> regBuf = stackalloc char[32];
            string regName;
            fixed (char* ptr = regBuf)
            {
                regName = dac.GetRegisterName(stackRef.Register, (uint)regBuf.Length, ptr, null) >= 0
                    ? ReadNullTerminatedString(regBuf)
                    : "<unknown register>";
            }
            console.Write(regName);
            if (stackRef.Offset != 0)
            {
                int offset = stackRef.Offset;
                if (offset > 0)
                {
                    console.Write($"+{offset:x}");
                }
                else
                {
                    console.Write($"-{-offset:x}");
                }
            }
            console.Write(": ");
        }

        if (stackRef.Address != 0)
        {
            console.Write(FormatDacAddress(stackRef.Address, memory.PointerSize, upperCase: false));
            console.Write(" -> ");
        }

        string objHex = FormatDacAddress(stackRef.Object, memory.PointerSize, upperCase: false);
        console.WriteDmlExec(objHex, dml && stackRef.Object != 0 ? $"!DumpObj /d {objHex}" : null, forceDml: forceDml);

        if ((stackRef.Flags & SosRefPinned) != 0)
        {
            console.Write(" (pinned)");
        }
        if ((stackRef.Flags & SosRefInterior) != 0)
        {
            console.Write(" (interior)");
        }

        if (stackRef.Object != 0 && (stackRef.Flags & SosRefInterior) == 0)
        {
            console.Write(" - ");
            console.Write(GetObjectTypeWithExtraInfo(stackRef.Object));
        }
        console.WriteLine();
    }

    private string GetObjectTypeWithExtraInfo(ulong address)
    {
        string typeName = dac.GetObjectTypeName(address, memory.PointerSize);
        if (typeName == "System.String")
        {
            Span<char> chars = stackalloc char[32];
            fixed (char* ptr = chars)
            {
                if (dac.GetObjectStringData(AsDacAddress(address), (uint)chars.Length, ptr, null) >= 0)
                {
                    return $"System.String: \"{ReadNullTerminatedString(chars)}\"";
                }
            }
        }
        return typeName;
    }

    private string GetAssemblyPrefix(ClrDataAddress methodDesc, char pathSeparator)
    {
        DacpMethodDescData mdData = default;
        if (dac.GetMethodDescData(methodDesc, 0, &mdData, 0, null, null) < 0)
        {
            return "";
        }
        DacpModuleData modData = default;
        if (dac.GetModuleData(mdData.ModulePtr, &modData) < 0)
        {
            return "";
        }
        DacComNullableByRef<IXCLRDataModule> modRef = new(isNullRef: false);
        if (dac.GetModule(mdData.ModulePtr, modRef) < 0 || modRef.Interface is not IXCLRDataModule dataModule)
        {
            return "";
        }

        Span<char> buffer = stackalloc char[NameCapacity];
        uint nameLen = 0;
        fixed (char* ptr = buffer)
        {
            if (dataModule.GetFileName((uint)buffer.Length, &nameLen, ptr) < 0 || buffer[0] == '\0')
            {
                return "";
            }
        }

        string fullPath = ReadNullTerminatedString(buffer);
        int sep = fullPath.LastIndexOf(pathSeparator);
        string fileName = sep >= 0 ? fullPath[(sep + 1)..] : fullPath;
        return fileName.Length > 0 ? fileName + "!" : "";
    }

    private void WriteNativeStackFrame(ulong sp, ulong ip)
    {
        console.Write($"{FormatDacAddress(sp, memory.PointerSize, upperCase: true)} {FormatDacAddress(ip, memory.PointerSize, upperCase: true)} ");

        INativeDebugSymbols? dbgEngSymbols = services.GetService<INativeDebugSymbols>();
        if (dbgEngSymbols is not null)
        {
            Span<byte> buffer = stackalloc byte[1024];
            fixed (byte* ptr = buffer)
            {
                if (dbgEngSymbols.GetNameByOffset(ip, ptr, (uint)buffer.Length, out _, out ulong displacement) >= 0 && buffer[0] != 0)
                {
                    console.Write(ReadUtf8NullTerminated(buffer));
                    if (displacement != 0)
                    {
                        console.Write($" + {displacement}");
                    }
                    if (!suppressLines && dbgEngSymbols.GetLineByOffset(ip, out uint line, ptr, (uint)buffer.Length, out _, out _) >= 0 && buffer[0] != 0)
                    {
                        console.Write($" at {ReadUtf8NullTerminated(buffer)}:{line}");
                    }
                }
            }
            console.WriteLine();
            return;
        }

        IModule? module = services.GetService<IModuleService>()?.GetModuleFromAddress(ip);
        IModuleSymbols? moduleSymbols = module?.Services.GetService<IModuleSymbols>();
        if (moduleSymbols is not null && moduleSymbols.TryGetSymbolName(ip, out string name, out ulong offset) && !string.IsNullOrEmpty(name))
        {
            console.Write(offset != 0 ? $"{name} + {offset}" : name);
            if (!suppressLines && services.GetService<INativeLldbServices>() is INativeLldbServices lldb)
            {
                Span<byte> lineBuf = stackalloc byte[1024];
                fixed (byte* ptr = lineBuf)
                {
                    if (lldb.GetLineByOffset(AsDacAddress(ip), out uint line, ptr, (uint)lineBuf.Length, out _, out _) >= 0 && lineBuf[0] != 0)
                    {
                        console.Write($" at {ReadUtf8NullTerminated(lineBuf)}:{line}");
                    }
                }
            }
        }
        console.WriteLine();
    }

    private static string ReadUtf8NullTerminated(ReadOnlySpan<byte> buffer)
    {
        int nul = buffer.IndexOf((byte)0);
        return Encoding.UTF8.GetString(nul >= 0 ? buffer[..nul] : buffer);
    }
}
