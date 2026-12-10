// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime;
using SOS.Hosting.Interop;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal readonly record struct AnnotatedInstruction(DisassembledInstruction Instruction, string? Annotation = null);

internal sealed class ClrUInstructionAnnotator
{
    private const int NumX86Regs = 8;
    private const int NumX64Regs = 16;

    private readonly ISOSDacInterface _dac;
    private readonly IMemoryService _memory;
    private readonly ITarget _target;
    private readonly ClrUDisassembler _disassembler;
    private readonly int _pointerSize;
    private readonly bool _is64Bit;
    private readonly bool _isWindows;

    private enum RegIndex
    {
        EAX = 0, ECX, EDX, EBX, ESP, EBP, ESI, EDI,
        R8, R9, R10, R11, R12, R13, R14, R15,
        NONE = -1,
    }

    private struct RegisterState
    {
        public ulong Value;
        public bool IsValid;
    }

    private readonly record struct RegNameInfo(RegIndex Index, string Name, int Size);

    private static readonly RegNameInfo[] s_x86RegNames =
    [
        new(RegIndex.EAX, "al", 1), new(RegIndex.EAX, "ah", 1),
        new(RegIndex.EBX, "bl", 1), new(RegIndex.EBX, "bh", 1),
        new(RegIndex.ECX, "cl", 1), new(RegIndex.ECX, "ch", 1),
        new(RegIndex.EDX, "dl", 1), new(RegIndex.EDX, "dh", 1),
        new(RegIndex.EAX, "ax", 2), new(RegIndex.EBX, "bx", 2),
        new(RegIndex.ECX, "cx", 2), new(RegIndex.EDX, "dx", 2),
        new(RegIndex.ESI, "si", 2), new(RegIndex.EDI, "di", 2),
        new(RegIndex.EBP, "bp", 2), new(RegIndex.ESP, "sp", 2),
        new(RegIndex.EAX, "eax", 4), new(RegIndex.EBX, "ebx", 4),
        new(RegIndex.ECX, "ecx", 4), new(RegIndex.EDX, "edx", 4),
        new(RegIndex.ESI, "esi", 4), new(RegIndex.EDI, "edi", 4),
        new(RegIndex.EBP, "ebp", 4), new(RegIndex.ESP, "esp", 4),
    ];

    private static readonly RegNameInfo[] s_x64RegNames =
    [
        ..s_x86RegNames,
        new(RegIndex.R8, "r8b", 1), new(RegIndex.R9, "r9b", 1),
        new(RegIndex.R10, "r10b", 1), new(RegIndex.R11, "r11b", 1),
        new(RegIndex.R12, "r12b", 1), new(RegIndex.R13, "r13b", 1),
        new(RegIndex.R14, "r14b", 1), new(RegIndex.R15, "r15b", 1),
        new(RegIndex.R8, "r8w", 2), new(RegIndex.R9, "r9w", 2),
        new(RegIndex.R10, "r10w", 2), new(RegIndex.R11, "r11w", 2),
        new(RegIndex.R12, "r12w", 2), new(RegIndex.R13, "r13w", 2),
        new(RegIndex.R14, "r14w", 2), new(RegIndex.R15, "r15w", 2),
        new(RegIndex.R8, "r8d", 4), new(RegIndex.R9, "r9d", 4),
        new(RegIndex.R10, "r10d", 4), new(RegIndex.R11, "r11d", 4),
        new(RegIndex.R12, "r12d", 4), new(RegIndex.R13, "r13d", 4),
        new(RegIndex.R14, "r14d", 4), new(RegIndex.R15, "r15d", 4),
        new(RegIndex.EAX, "rax", 8), new(RegIndex.EBX, "rbx", 8),
        new(RegIndex.ECX, "rcx", 8), new(RegIndex.EDX, "rdx", 8),
        new(RegIndex.ESI, "rsi", 8), new(RegIndex.EDI, "rdi", 8),
        new(RegIndex.EBP, "rbp", 8), new(RegIndex.ESP, "rsp", 8),
        new(RegIndex.R8, "r8", 8), new(RegIndex.R9, "r9", 8),
        new(RegIndex.R10, "r10", 8), new(RegIndex.R11, "r11", 8),
        new(RegIndex.R12, "r12", 8), new(RegIndex.R13, "r13", 8),
        new(RegIndex.R14, "r14", 8), new(RegIndex.R15, "r15", 8),
    ];

    public ClrUInstructionAnnotator(
        ISOSDacInterface dac,
        IMemoryService memory,
        ITarget target,
        ClrUDisassembler disassembler)
    {
        _dac = dac;
        _memory = memory;
        _target = target;
        _disassembler = disassembler;
        _pointerSize = memory.PointerSize;
        _is64Bit = _pointerSize == 8;
        _isWindows = target.OperatingSystem == OSPlatform.Windows;
    }

    public IEnumerable<AnnotatedInstruction> Annotate(IEnumerable<DisassembledInstruction> instructions) =>
        _target.Architecture switch
        {
            Architecture.X86 or Architecture.X64 => AnnotateX86OrX64(instructions),
            Architecture.Arm64 => AnnotateArm64(instructions),
            Architecture.Arm => AnnotateArm(instructions),
            _ => AnnotateNone(instructions),
        };

    private static AnnotatedInstruction CreateAnnotated(DisassembledInstruction inst, string? annotation = null)
    {
        if (inst.IsGcStress)
        {
            annotation = annotation is null ? " (gcstress)" : $" (gcstress){annotation}";
        }
        return new AnnotatedInstruction(inst, annotation);
    }

    private static IEnumerable<AnnotatedInstruction> AnnotateNone(IEnumerable<DisassembledInstruction> instructions)
    {
        foreach (DisassembledInstruction inst in instructions)
        {
            yield return CreateAnnotated(inst);
        }
    }

    private IEnumerable<AnnotatedInstruction> AnnotateX86OrX64(IEnumerable<DisassembledInstruction> instructions)
    {
        RegisterState[] regs = new RegisterState[_is64Bit ? NumX64Regs : NumX86Regs];

        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // e.g. "00007ff8`12340010 48b978563412f87f0000 mov rcx,7ff812345678h"
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw instruction bytes

            string? annotation = null;

            if (StartsWithAt(line, pos, "mov "))
            {
                // Track constant/register/deref into dest, e.g. "mov rcx, 7ff812345678h" or "mov rax, qword ptr [7ff812345678h]"
                NextTerm(line, ref pos);
                RegIndex dest = FindReg(line, pos, out _);
                if (dest != RegIndex.NONE)
                {
                    NextTerm(line, ref pos);
                    if (FindSrc(line, pos, regs, out ulong value, out bool isDigit))
                    {
                        regs[(int)dest].IsValid = true;
                        regs[(int)dest].Value = value;
                        if (isDigit)
                        {
                            annotation = FormatValue(value, includeManagedCall: false, includeNativeSymbol: false);
                        }
                    }
                    else
                    {
                        regs[(int)dest].IsValid = false;
                    }
                }
            }
            else if (StartsWithAt(line, pos, "call "))
            {
                // Resolve direct or register call target, e.g. "call 00007ff8`12345678" or "call rax"
                NextTerm(line, ref pos);
                if (FindSrc(line, pos, regs, out ulong value, out bool isDigit))
                {
                    if (isDigit && inst.IsGcStress)
                    {
                        value = unchecked(value + (inst.Address - inst.SourceAddress));
                    }
                    annotation = FormatCall(value, regs);
                }

                // Invalidate caller-saved (volatile) registers across the call
                regs[(int)RegIndex.EAX].IsValid = false;
                regs[(int)RegIndex.ECX].IsValid = false;
                regs[(int)RegIndex.EDX].IsValid = false;
                if (_is64Bit)
                {
                    regs[(int)RegIndex.R8].IsValid = false;
                    regs[(int)RegIndex.R9].IsValid = false;
                    regs[(int)RegIndex.R10].IsValid = false;
                    regs[(int)RegIndex.R11].IsValid = false;
                }
            }
            else if (StartsWithAt(line, pos, "lea "))
            {
                // Track effective address without annotating, e.g. "lea rax, [00007ff8`12345678]"
                NextTerm(line, ref pos);
                RegIndex dest = FindReg(line, pos, out _);
                if (dest != RegIndex.NONE)
                {
                    NextTerm(line, ref pos);
                    if (FindSrc(line, pos, regs, out ulong value, out _))
                    {
                        regs[(int)dest].IsValid = true;
                        regs[(int)dest].Value = value;
                    }
                    else
                    {
                        regs[(int)dest].IsValid = false;
                    }
                }
            }
            else if (StartsWithAt(line, pos, "push "))
            {
                // Annotate immediate/address pushes (x86), e.g. "push 12345678h"
                NextTerm(line, ref pos);
                if (FindSrc(line, pos, regs, out ulong value, out bool isDigit) && isDigit)
                {
                    annotation = FormatValue(value, includeManagedCall: false, includeNativeSymbol: false);
                }
            }
            else
            {
                // Any other instruction writing to a register invalidates its tracked value
                NextTerm(line, ref pos);
                RegIndex dest = FindReg(line, pos, out _);
                if (dest != RegIndex.NONE)
                {
                    regs[(int)dest].IsValid = false;
                }
            }

            yield return CreateAnnotated(inst, annotation);
        }
    }

    private IEnumerable<AnnotatedInstruction> AnnotateArm64(IEnumerable<DisassembledInstruction> instructions)
    {
        ulong accumulatedConstant = 0;
        bool loBitsSet = false;
        bool hiBitsSet = false;
        DisassembledInstruction? pending = null;

        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // e.g. "00007ff8`12340000 d28acf00 mov x0, #0x5678"
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw instruction bytes

            if (pending is DisassembledInstruction prev)
            {
                // Flush the buffered movk; annotate it if the mov/movk sequence just ended
                string? pendingAnnotation = null;
                if (loBitsSet && hiBitsSet && !StartsWithAt(line, pos, "movk "))
                {
                    pendingAnnotation = FormatValue(accumulatedConstant, includeManagedCall: false, includeNativeSymbol: true);
                    accumulatedConstant = 0;
                }
                yield return CreateAnnotated(prev, pendingAnnotation);
                pending = null;
            }

            if (StartsWithAt(line, pos, "mov "))
            {
                // Low 16 bits starting a 64-bit constant, e.g. "mov x0, #0x5678" -> accumulatedConstant = 0x5678
                int hashIdx = line.IndexOf('#', pos);
                if (hashIdx >= 0 && GetValueFromExpr(line, hashIdx, out ulong val))
                {
                    accumulatedConstant = val;
                    loBitsSet = true;
                }
                yield return CreateAnnotated(inst);
            }
            else if (StartsWithAt(line, pos, "movk "))
            {
                // Upper 16-bit chunk, e.g. "movk x0, #0x1234, lsl #16" -> accumulatedConstant += 0x1234 << 16
                // Buffered in 'pending' so the annotation lands on the final movk in the sequence.
                int firstHash = line.IndexOf('#', pos);
                int lastHash = line.LastIndexOf('#');
                if (firstHash >= 0 && lastHash > firstHash && accumulatedConstant > 0 &&
                    GetValueFromExpr(line, lastHash, out ulong shiftAmount) &&
                    GetValueFromExpr(line, firstHash, out ulong constant))
                {
                    accumulatedConstant = unchecked(accumulatedConstant + (constant << (int)shiftAmount));
                    hiBitsSet = true;
                }
                pending = inst;
            }
            else
            {
                accumulatedConstant = 0;
                loBitsSet = false;
                hiBitsSet = false;
                // Resolved literal/target value after '=', e.g. "ldr x0, [00007ff8`12340040]=00007ff8`12345678"
                string? annotation = null;
                int eqIdx = line.IndexOf('=', pos);
                if (eqIdx >= 0 && GetValueFromExpr(line, eqIdx + 1, out ulong val))
                {
                    annotation = FormatValue(val, includeManagedCall: false, includeNativeSymbol: true);
                }
                yield return CreateAnnotated(inst, annotation);
            }
        }

        if (pending is DisassembledInstruction last)
        {
            string? lastAnnotation = loBitsSet && hiBitsSet
                ? FormatValue(accumulatedConstant, includeManagedCall: false, includeNativeSymbol: true)
                : null;
            yield return CreateAnnotated(last, lastAnnotation);
        }
    }

    private IEnumerable<AnnotatedInstruction> AnnotateArm(IEnumerable<DisassembledInstruction> instructions)
    {
        bool lastWasMovW = false;
        ulong lowBits = 0;

        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // e.g. "00a12340 f2456078 movw r0, #0x5678"
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw instruction bytes

            string? annotation = null;
            if (StartsWithAt(line, pos, "movw ") || StartsWithAt(line, pos, "mov "))
            {
                // Low 16 bits of a 32-bit immediate pair, e.g. "movw r0, #0x5678" -> lowBits = 0x5678
                int hashIdx = line.IndexOf('#', pos);
                if (hashIdx >= 0 && GetValueFromExpr(line, hashIdx, out ulong val))
                {
                    lowBits = val;
                    lastWasMovW = true;
                }
            }
            else
            {
                if (StartsWithAt(line, pos, "movt ") && lastWasMovW)
                {
                    // High 16 bits completing the pair, e.g. "movt r0, #0x1234" -> 0x12345678
                    int hashIdx = line.IndexOf('#', pos);
                    if (hashIdx >= 0 && GetValueFromExpr(line, hashIdx, out ulong highBits))
                    {
                        annotation = FormatValue((highBits << 16) | lowBits, includeManagedCall: true, includeNativeSymbol: true);
                    }
                }
                else
                {
                    // Resolved literal/target value after '=', e.g. "ldr r0, [00a12358]=12345678" -> val = 0x12345678
                    int eqIdx = line.IndexOf('=', pos);
                    if (eqIdx >= 0 && GetValueFromExpr(line, eqIdx + 1, out ulong val))
                    {
                        annotation = FormatValue(val, includeManagedCall: true, includeNativeSymbol: true);
                    }
                }
                lastWasMovW = false;
            }

            yield return CreateAnnotated(inst, annotation);
        }
    }

    private unsafe string? GetHelperFuncName(ulong address)
    {
        Span<byte> buffer = stackalloc byte[128];
        fixed (byte* pBuf = buffer)
        {
            if (_dac.GetJitHelperFunctionName(ToClrDataAddress(address, _pointerSize), (uint)buffer.Length, pBuf, null) == 0 && buffer[0] != 0)
            {
                return ComStringHelpers.ReadNullTerminatedUtf8String(buffer);
            }
        }
        return null;
    }

    private unsafe ulong GetMethodDescForCall(ulong callee)
    {
        if (!TryGetCalleeSite(callee, out ulong ip))
        {
            return 0;
        }

        ClrDataAddress md = 0;
        if (_dac.GetMethodDescPtrFromIP(ToClrDataAddress(ip, _pointerSize), &md) == 0 && md != 0)
        {
            return ToTargetAddress(md, _pointerSize);
        }

        // Check for jmp thunk
        ulong nextIp = ip;
        string line = _disassembler.DisassembleSingle(ref nextIp);
        int pos = 0;
        NextTerm(line, ref pos);
        NextTerm(line, ref pos);
        if (StartsWithAt(line, pos, "jmp "))
        {
            NextTerm(line, ref pos);
            if (GetValueFromExpr(line, pos, out ulong target) &&
                _dac.GetMethodDescPtrFromIP(ToClrDataAddress(target, _pointerSize), &md) == 0 && md != 0)
            {
                return ToTargetAddress(md, _pointerSize);
            }
        }

        return 0;
    }

    private bool TryGetCalleeSite(ulong ip, out ulong ipCallee)
    {
        Span<byte> inst = stackalloc byte[2];
        for (int hops = 0; hops < 32; hops++)
        {
            if (!_memory.ReadMemory(ip, inst, out int read) || read < 2)
            {
                ipCallee = 0;
                return false;
            }

            if (inst[0] == 0xEB)
            {
                ip = unchecked(ip + 2UL + (ulong)(long)(sbyte)inst[1]);
            }
            else if (inst[0] == 0xE9)
            {
                if (!TryReadUInt32(ip + 1, out uint dispRaw))
                {
                    ipCallee = 0;
                    return false;
                }
                ip = unchecked(ip + 5UL + (ulong)(long)(int)dispRaw);
            }
            else if (inst[0] == 0xFF && (inst[1] & 0x38) == 0x20)
            {
                if (inst[1] == 0x25)
                {
                    if (!TryReadUInt32(ip + 2, out uint disp))
                    {
                        ipCallee = 0;
                        return false;
                    }
                    if (!TryReadUInt32(disp, out uint target))
                    {
                        ipCallee = 0;
                        return false;
                    }
                    ip = target;
                }
                else
                {
                    ipCallee = 0;
                    return false;
                }
            }
            else
            {
                ipCallee = ip;
                return true;
            }
        }

        ipCallee = ip;
        return true;
    }

    private unsafe string? FormatCall(ulong callee, RegisterState[] regs)
    {
        ulong methodDesc = GetMethodDescForCall(callee);
        if (methodDesc != 0)
        {
            DacpMethodDescData mdData = default;
            ClrDataAddress dacMd = ToClrDataAddress(methodDesc, _pointerSize);
            if (_dac.GetMethodDescData(dacMd, 0, &mdData, 0, null, null) == 0)
            {
                string mdName = _dac.GetMethodName(dacMd) ?? string.Empty;
                return $" ({mdName}, mdToken: {FormatDacAddress(mdData.MDToken, _pointerSize, upperCase: _isWindows)})";
            }
        }

        if (_target.Architecture == Architecture.X64)
        {
            AMD64Context ctx = new()
            {
                ContextFlags = AMD64Context.ContextControl | AMD64Context.ContextInteger,
                Rip = callee,
            };
            if (regs[(int)RegIndex.EAX].IsValid) { ctx.Rax = regs[(int)RegIndex.EAX].Value; }
            if (regs[(int)RegIndex.ECX].IsValid) { ctx.Rcx = regs[(int)RegIndex.ECX].Value; }
            if (regs[(int)RegIndex.EDX].IsValid) { ctx.Rdx = regs[(int)RegIndex.EDX].Value; }
            if (regs[(int)RegIndex.EBX].IsValid) { ctx.Rbx = regs[(int)RegIndex.EBX].Value; }
            if (regs[(int)RegIndex.ESP].IsValid) { ctx.Rsp = regs[(int)RegIndex.ESP].Value; }
            if (regs[(int)RegIndex.EBP].IsValid) { ctx.Rbp = regs[(int)RegIndex.EBP].Value; }
            if (regs[(int)RegIndex.ESI].IsValid) { ctx.Rsi = regs[(int)RegIndex.ESI].Value; }
            if (regs[(int)RegIndex.EDI].IsValid) { ctx.Rdi = regs[(int)RegIndex.EDI].Value; }
            if (regs[(int)RegIndex.R8].IsValid) { ctx.R8 = regs[(int)RegIndex.R8].Value; }
            if (regs[(int)RegIndex.R9].IsValid) { ctx.R9 = regs[(int)RegIndex.R9].Value; }
            if (regs[(int)RegIndex.R10].IsValid) { ctx.R10 = regs[(int)RegIndex.R10].Value; }
            if (regs[(int)RegIndex.R11].IsValid) { ctx.R11 = regs[(int)RegIndex.R11].Value; }
            if (regs[(int)RegIndex.R12].IsValid) { ctx.R12 = regs[(int)RegIndex.R12].Value; }
            if (regs[(int)RegIndex.R13].IsValid) { ctx.R13 = regs[(int)RegIndex.R13].Value; }
            if (regs[(int)RegIndex.R14].IsValid) { ctx.R14 = regs[(int)RegIndex.R14].Value; }
            if (regs[(int)RegIndex.R15].IsValid) { ctx.R15 = regs[(int)RegIndex.R15].Value; }

            ClrDataAddress targetIp = 0;
            ClrDataAddress targetMd = 0;
            if (_dac.GetJumpThunkTarget(&ctx, &targetIp, &targetMd) == 0)
            {
                if (targetMd != 0)
                {
                    DacpMethodDescData mdData = default;
                    if (_dac.GetMethodDescData(targetMd, 0, &mdData, 0, null, null) == 0)
                    {
                        string mdName = _dac.GetMethodName(targetMd) ?? string.Empty;
                        return $" ({mdName}, mdToken: {FormatDacAddress(mdData.MDToken, _pointerSize, upperCase: _isWindows)})";
                    }
                }
                ulong nextCallee = ToTargetAddress(targetIp, _pointerSize);
                if (nextCallee != 0 && nextCallee != callee)
                {
                    return FormatCall(nextCallee, regs);
                }
            }
        }

        string? helper = GetHelperFuncName(callee);
        if (helper is not null)
        {
            return $" (JitHelp: {helper})";
        }

        if (_disassembler.TryGetNameByOffset(callee, out string symbol))
        {
            return $" ({symbol})";
        }

        return null;
    }

    private unsafe string? FormatValue(ulong value, bool includeManagedCall, bool includeNativeSymbol)
    {
        if (value == 0)
        {
            return null;
        }

        if (_target.Architecture == Architecture.Arm)
        {
            value = _isWindows ? (value & ~1UL) : (value | 1UL);
        }

        ClrDataAddress dacVal = ToClrDataAddress(value, _pointerSize);

        // MethodTable?
        DacpMethodTableData mtData = default;
        if (_dac.GetMethodTableData(dacVal, &mtData) == 0)
        {
            string mtName = _dac.GetMethodTableName(dacVal) ?? string.Empty;
            return $" (MT: {mtName})";
        }

        // Managed object or string?
        if (_memory.ReadPointer(value, out ulong mtPtr) && mtPtr != 0)
        {
            if (TryReadStringObject(dacVal, out string strContent))
            {
                return $" (\"{strContent}\")";
            }
            ClrDataAddress dacMt = ToClrDataAddress(mtPtr, _pointerSize);
            if (_dac.GetMethodTableData(dacMt, &mtData) == 0)
            {
                string objTypeName = _dac.GetMethodTableName(dacMt) ?? string.Empty;
                return $" (Object: {objTypeName})";
            }
        }

        // MethodDesc?
        DacpMethodDescData mdData = default;
        if (_dac.GetMethodDescData(dacVal, 0, &mdData, 0, null, null) == 0)
        {
            string mdName = _dac.GetMethodName(dacVal) ?? string.Empty;
            return $" (MD: {mdName})";
        }

        // JitHelper?
        string? helper = GetHelperFuncName(value);
        if (helper is not null)
        {
            return $" (JitHelp: {helper})";
        }

        if (includeManagedCall)
        {
            ClrDataAddress md = 0;
            if (_dac.GetMethodDescPtrFromIP(dacVal, &md) == 0 && md != 0)
            {
                string mdName = _dac.GetMethodName(md) ?? string.Empty;
                return $" (code for MD: {mdName})";
            }
        }

        if (includeNativeSymbol && _disassembler.TryGetNameByOffset(value, out string symbol))
        {
            return $" ({symbol})";
        }

        return null;
    }

    private unsafe bool TryReadStringObject(ClrDataAddress dacAddr, out string content)
    {
        content = string.Empty;
        DacpUsefulGlobalsData globals = default;
        if (_dac.GetUsefulGlobals(&globals) != 0 || globals.StringMethodTable == 0)
        {
            return false;
        }
        DacpObjectData objData = default;
        if (_dac.GetObjectData(dacAddr, &objData) != 0 || objData.MethodTable != globals.StringMethodTable)
        {
            return false;
        }
        Span<char> buf = stackalloc char[256];
        fixed (char* pBuf = buf)
        {
            if (_dac.GetObjectStringData(dacAddr, (uint)buf.Length, pBuf, null) != 0)
            {
                return false;
            }
            content = ReadNullTerminatedString(buf);
            return true;
        }
    }

    private RegIndex FindReg(string text, int pos, out int nameLen)
    {
        RegNameInfo[] table = _is64Bit ? s_x64RegNames : s_x86RegNames;
        foreach (RegNameInfo entry in table)
        {
            if (StartsWithAt(text, pos, entry.Name))
            {
                nameLen = entry.Name.Length;
                return entry.Index;
            }
        }
        nameLen = 0;
        return RegIndex.NONE;
    }

    private bool FindSrc(string text, int pos, RegisterState[] regs, out ulong value, out bool isDigit)
    {
        if (GetValueFromExpr(text, pos, out value))
        {
            isDigit = true;
            return true;
        }

        isDigit = false;
        bool byRef = IsByRef(text, ref pos);
        RegIndex index = FindReg(text, pos, out int regNameLen);
        if (index != RegIndex.NONE && regs[(int)index].IsValid)
        {
            value = regs[(int)index].Value;
            pos += regNameLen;
            char ch = pos < text.Length ? text[pos] : '\0';
            if ((IsTermSep(ch) && !byRef) || (ch == ']' && byRef))
            {
                if (byRef)
                {
                    if (_memory.ReadPointer(value, out ulong deref))
                    {
                        value = deref;
                    }
                }
                return true;
            }
        }

        value = 0;
        return false;
    }

    private bool GetValueFromExpr(string text, int pos, out ulong value)
    {
        value = 0;
        int cur = pos;
        bool byRef = IsByRef(text, ref cur);

        if (cur < text.Length && text[cur] == '#')
        {
            cur++;
        }

        bool negative = false;
        if (cur < text.Length && text[cur] == '-')
        {
            cur++;
            negative = true;
        }

        if (cur < text.Length && (StartsWithAt(text, cur, "0x") || IsHexDigit(text[cur])))
        {
            if (TryParseHexNumber(text, cur, out ulong parsed, out int endPos))
            {
                char endCh = endPos < text.Length ? text[endPos] : '\0';
                if ((!byRef && IsTermSep(endCh)) || (byRef && endCh == ']'))
                {
                    value = negative ? unchecked((ulong)(-(long)parsed)) : parsed;
                    if (byRef)
                    {
                        if (_memory.ReadPointer(value, out ulong deref))
                        {
                            value = deref;
                        }
                    }
                    return true;
                }
            }
        }

        // Handle mscorlib+0xed310 (6e24d310)
        if (!byRef)
        {
            int p = cur;
            if (StartsWithAt(text, p, "offset "))
            {
                p += 7;
            }
            while (p < text.Length && text[p] != ' ' && text[p] != '+')
            {
                p++;
            }
            if (p < text.Length && text[p] == '+')
            {
                NextTerm(text, ref p);
                if (p < text.Length && text[p] == '(')
                {
                    p++;
                    if (TryParseHexNumber(text, p, out ulong parsed, out int endPos) &&
                        endPos < text.Length && text[endPos] == ')')
                    {
                        value = parsed;
                        return true;
                    }
                }
            }
        }
        else
        {
            // Handle dword/qword ptr [mscorlib+0x2bd788 (02ead788)], including symbol names that contain '('.
            int closeIdx = text.IndexOf(")]", cur, StringComparison.Ordinal);
            if (closeIdx > cur)
            {
                int openIdx = text.LastIndexOf('(', closeIdx - 1);
                if (openIdx >= cur &&
                    TryParseHexNumber(text, openIdx + 1, out ulong parsed, out int endPos) &&
                    endPos == closeIdx)
                {
                    value = parsed;
                    if (_memory.ReadPointer(value, out ulong deref))
                    {
                        value = deref;
                    }
                    return true;
                }
            }
        }

        if (_is64Bit && !byRef && StartsWithAt(text, cur, "CLRStub["))
        {
            int p = cur;
            while (p < text.Length && text[p] != '(')
            {
                p++;
            }
            if (p < text.Length && text[p] == '(')
            {
                p++;
                if (TryParseHexNumber(text, p, out ulong parsed, out int endPos) &&
                    endPos < text.Length && text[endPos] == ')')
                {
                    value = parsed;
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsByRef(string text, ref int pos)
    {
        if (pos >= text.Length)
        {
            return false;
        }
        if (text[pos] == '[')
        {
            pos++;
            return true;
        }
        if (_target.Architecture is not (Architecture.Arm or Architecture.Arm64))
        {
            string ptrPrefix = _is64Bit ? "qword ptr [" : "dword ptr [";
            if (StartsWithAt(text, pos, ptrPrefix))
            {
                pos += ptrPrefix.Length;
                return true;
            }
            string dsPrefix = _is64Bit ? "qword ptr ds:[" : "dword ptr ds:[";
            if (StartsWithAt(text, pos, dsPrefix))
            {
                pos += dsPrefix.Length;
                return true;
            }
        }
        return false;
    }

    private void NextTerm(string text, ref int pos)
    {
        if (IsByRef(text, ref pos))
        {
            while (pos < text.Length && text[pos] != ']')
            {
                pos++;
            }
            if (pos < text.Length && text[pos] == ']')
            {
                pos++;
            }
        }

        while (pos < text.Length && !IsTermSep(text[pos]))
        {
            pos++;
        }

        while (pos < text.Length && IsTermSep(text[pos]))
        {
            pos++;
        }
    }

    private bool TryParseHexNumber(string text, int pos, out ulong value, out int endPos)
    {
        value = 0;
        endPos = pos;
        int cur = pos;
        if (StartsWithAt(text, cur, "0x") || StartsWithAt(text, cur, "0X"))
        {
            cur += 2;
        }

        int start1 = cur;
        while (cur < text.Length && IsHexDigit(text[cur]))
        {
            cur++;
        }
        if (cur == start1)
        {
            return false;
        }

        if (_is64Bit && cur + 1 < text.Length && text[cur] == '`' && IsHexDigit(text[cur + 1]))
        {
            if (!ulong.TryParse(text.AsSpan(start1, cur - start1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hi))
            {
                return false;
            }
            int start2 = cur + 1;
            cur = start2;
            while (cur < text.Length && IsHexDigit(text[cur]))
            {
                cur++;
            }
            if (!ulong.TryParse(text.AsSpan(start2, cur - start2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong lo))
            {
                return false;
            }
            value = (hi << 32) | lo;
        }
        else
        {
            if (!ulong.TryParse(text.AsSpan(start1, cur - start1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }
        }

        if (cur < text.Length && (text[cur] == 'h' || text[cur] == 'H'))
        {
            cur++;
        }

        endPos = cur;
        return true;
    }

    private bool TryReadUInt32(ulong address, out uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        if (_memory.ReadMemory(address, buf, out int read) && read == 4)
        {
            value = BinaryPrimitives.ReadUInt32LittleEndian(buf);
            return true;
        }
        value = 0;
        return false;
    }

    private static bool IsTermSep(char ch) => ch == '\0' || char.IsWhiteSpace(ch) || ch == ',';

    private static bool IsHexDigit(char ch) =>
        (ch >= '0' && ch <= '9') ||
        (ch >= 'a' && ch <= 'f') ||
        (ch >= 'A' && ch <= 'F');

    private static bool StartsWithAt(string text, int pos, string prefix) =>
        pos >= 0 && pos + prefix.Length <= text.Length &&
        text.AsSpan(pos, prefix.Length).Equals(prefix.AsSpan(), StringComparison.Ordinal);
}
