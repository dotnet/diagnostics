// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class X86X64InstructionAnnotator(
    ISOSDacInterface dac,
    IMemoryService memory,
    ITarget target,
    ClrUDisassembler disassembler)
    : ClrUInstructionAnnotator(dac, memory, target, disassembler)
{
    private const int NumX86Regs = 8;
    private const int NumX64Regs = 16;
    private const int MaxJumpThunkDepth = 8;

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

    public override IEnumerable<AnnotatedInstruction> Annotate(IEnumerable<DisassembledInstruction> instructions)
    {
        RegisterState[] regs = new RegisterState[Is64Bit ? NumX64Regs : NumX86Regs];

        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // e.g. "00007ff8`12340010 48b978563412f87f0000 mov rcx,7ff812345678h"
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw instruction bytes

            string? annotation = null;

            if (StartsWithAt(line, pos, "mov ") || StartsWithAt(line, pos, "movabs "))
            {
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
                if (Is64Bit)
                {
                    regs[(int)RegIndex.R8].IsValid = false;
                    regs[(int)RegIndex.R9].IsValid = false;
                    regs[(int)RegIndex.R10].IsValid = false;
                    regs[(int)RegIndex.R11].IsValid = false;
                }
            }
            else if (StartsWithAt(line, pos, "lea "))
            {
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
                NextTerm(line, ref pos);
                if (FindSrc(line, pos, regs, out ulong value, out bool isDigit) && isDigit)
                {
                    annotation = FormatValue(value, includeManagedCall: false, includeNativeSymbol: false);
                }
            }
            else
            {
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

    private unsafe string? FormatCall(ulong callee, RegisterState[] regs, int depth = 0)
    {
        ulong methodDesc = GetMethodDescForCall(callee);
        if (methodDesc != 0)
        {
            DacpMethodDescData mdData = default;
            ClrDataAddress dacMd = ToClrDataAddress(methodDesc, PointerSize);
            if (Dac.GetMethodDescData(dacMd, 0, &mdData, 0, null, null) == 0)
            {
                string mdName = Dac.GetMethodName(dacMd) ?? string.Empty;
                return $" ({mdName}, mdToken: {FormatDacAddress(mdData.MDToken, PointerSize, upperCase: IsWindows)})";
            }
        }

        if (Target.Architecture == Architecture.X64)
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
            if (Dac.GetJumpThunkTarget(&ctx, &targetIp, &targetMd) == 0)
            {
                if (targetMd != 0)
                {
                    DacpMethodDescData mdData = default;
                    if (Dac.GetMethodDescData(targetMd, 0, &mdData, 0, null, null) == 0)
                    {
                        string mdName = Dac.GetMethodName(targetMd) ?? string.Empty;
                        return $" ({mdName}, mdToken: {FormatDacAddress(mdData.MDToken, PointerSize, upperCase: IsWindows)})";
                    }
                }
                ulong nextCallee = ToTargetAddress(targetIp, PointerSize);
                if (nextCallee != 0 && nextCallee != callee && depth < MaxJumpThunkDepth)
                {
                    return FormatCall(nextCallee, regs, depth + 1);
                }
            }
        }

        string? helper = Dac.GetJitHelperFunctionName(ToClrDataAddress(callee, PointerSize));
        if (helper is not null)
        {
            return $" (JitHelp: {helper})";
        }

        if (Disassembler.TryGetNameByOffset(callee, out string symbol))
        {
            return $" ({symbol})";
        }

        return null;
    }

    private RegIndex FindReg(string text, int pos, out int nameLen)
    {
        RegNameInfo[] table = Is64Bit ? s_x64RegNames : s_x86RegNames;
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
                if (byRef && Memory.ReadPointer(value, out ulong deref))
                {
                    value = deref;
                }
                return true;
            }
        }

        value = 0;
        return false;
    }

    protected override bool IsByRef(string text, ref int pos)
    {
        if (base.IsByRef(text, ref pos))
        {
            return true;
        }
        string ptrPrefix = Is64Bit ? "qword ptr [" : "dword ptr [";
        if (StartsWithAt(text, pos, ptrPrefix))
        {
            pos += ptrPrefix.Length;
            return true;
        }
        string dsPrefix = Is64Bit ? "qword ptr ds:[" : "dword ptr ds:[";
        if (StartsWithAt(text, pos, dsPrefix))
        {
            pos += dsPrefix.Length;
            return true;
        }
        return false;
    }

    private unsafe ulong GetMethodDescForCall(ulong callee)
    {
        if (!TryGetCalleeSite(callee, out ulong ip))
        {
            return 0;
        }

        if (TryResolveMethodDescFromIP(ip, out ClrDataAddress md))
        {
            return ToTargetAddress(md, PointerSize);
        }

        // Check for jmp thunk
        ulong nextIp = ip;
        string line = Disassembler.DisassembleSingle(ref nextIp);
        int pos = 0;
        NextTerm(line, ref pos);
        NextTerm(line, ref pos);
        if (StartsWithAt(line, pos, "jmp "))
        {
            NextTerm(line, ref pos);
            if (GetValueFromExpr(line, pos, out ulong target) &&
                TryResolveMethodDescFromIP(target, out md))
            {
                return ToTargetAddress(md, PointerSize);
            }
        }

        return 0;
    }

    private bool TryGetCalleeSite(ulong ip, out ulong ipCallee)
    {
        Span<byte> inst = stackalloc byte[2];
        Span<byte> rel = stackalloc byte[4];
        for (int hops = 0; hops < 32; hops++)
        {
            if (!Memory.ReadMemory(ip, inst, out int read) || read < 2)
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
                if (!Memory.ReadMemory(ip + 1, rel, out read) || read < 4)
                {
                    ipCallee = 0;
                    return false;
                }
                int offset = BinaryPrimitives.ReadInt32LittleEndian(rel);
                ip = unchecked(ip + 5UL + (ulong)(long)offset);
            }
            else if (inst[0] == 0xFF && inst[1] == 0x25)
            {
                if (!Memory.ReadMemory(ip + 2, rel, out read) || read < 4)
                {
                    ipCallee = 0;
                    return false;
                }
                ulong ptrAddr = Is64Bit
                    ? unchecked(ip + 6UL + (ulong)(long)BinaryPrimitives.ReadInt32LittleEndian(rel))
                    : BinaryPrimitives.ReadUInt32LittleEndian(rel);
                if (Memory.ReadPointer(ptrAddr, out ulong target))
                {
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
}
