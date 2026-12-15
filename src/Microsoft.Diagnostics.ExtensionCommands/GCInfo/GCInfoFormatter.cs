// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal static class GCInfoFormatter
{
    private static readonly string[] s_x86Regs = ["eax", "ecx", "edx", "ebx", "esp", "ebp", "esi", "edi"];
    private static readonly string[] s_amd64Regs = ["rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];
    private static readonly string[] s_armRegs = ["r0", "r1", "r2", "r3", "r4", "r5", "r6", "r7", "r8", "r9", "r10", "r11", "r12", "sp", "lr", "pc"];
    private static readonly string[] s_arm64Regs =
    [
        "x0", "x1", "x2", "x3", "x4", "x5", "x6", "x7",
        "x8", "x9", "x10", "x11", "x12", "x13", "x14", "x15",
        "x16", "x17", "x18", "x19", "x20", "x21", "x22", "x23",
        "x24", "x25", "x26", "x27", "x28", "fp", "lr", "sp",
    ];
    private static readonly string[] s_loongArch64Regs =
    [
        "r0", "ra", "tp", "sp", "a0", "a1", "a2", "a3",
        "a4", "a5", "a6", "a7", "t0", "t1", "t2", "t3",
        "t4", "t5", "t6", "t7", "t8", "x0", "fp", "s0",
        "s1", "s2", "s3", "s4", "s5", "s6", "s7", "s8",
    ];
    private static readonly string[] s_riscv64Regs =
    [
        "r0", "ra", "sp", "gp", "tp", "t0", "t1", "t2",
        "fp", "s1", "a0", "a1", "a2", "a3", "a4", "a5",
        "a6", "a7", "s2", "s3", "s4", "s5", "s6", "s7",
        "s8", "s9", "s10", "s11", "t3", "t4", "t5", "t6",
    ];

    public static string GetRegisterName(Architecture architecture, uint registerNumber)
    {
        string[]? table = architecture switch
        {
            Architecture.X86 => s_x86Regs,
            Architecture.X64 => s_amd64Regs,
            Architecture.Arm => s_armRegs,
            Architecture.Arm64 => s_arm64Regs,
            (Architecture)6 /* LoongArch64 */ => s_loongArch64Regs,
            (Architecture)9 /* RiscV64 */ => s_riscv64Regs,
            _ => null,
        };
        return table is not null && registerNumber < (uint)table.Length ? table[registerNumber] : "???";
    }

    public static void Write(IConsoleService console, Architecture architecture, GCInfoData gcInfo, bool printHeader = true)
    {
        SOSGCInfoHeader header = gcInfo.Header;
        if (printHeader)
        {
            WriteHeader(console, architecture, gcInfo);
        }

        string frameRegName = header.StackBaseRegister != 0xFFFFFFFF
            ? GetRegisterName(architecture, header.StackBaseRegister)
            : "sp";

        bool IsStaticUntracked(in SOSGCSlotLifetime s) =>
            (s.GcFlags & 4) != 0 && s.BeginOffset == 0 && s.EndOffset == header.CodeSize;

        string FormatStackSlot(in SOSGCSlotLifetime s)
        {
            string baseReg = s.BaseRegister switch
            {
                0 => "sp",
                1 => frameRegName,
                2 => "caller.sp",
                _ => "???",
            };
            return $"{baseReg}{FormatSignedHex(s.SpOffset)}";
        }

        void WriteSlot(in SOSGCSlotLifetime s, string sign)
        {
            string slotName = s.IsRegister != 0 ? GetRegisterName(architecture, s.RegisterNumber) : FormatStackSlot(in s);
            console.Write($" {sign}{slotName}");
            if ((s.GcFlags & 1) != 0)
            {
                console.Write(" (interior)");
            }
            if ((s.GcFlags & 2) != 0)
            {
                console.Write(" (pinned)");
            }
            if ((s.GcFlags & 4) != 0 && !IsStaticUntracked(in s))
            {
                console.Write(" (untracked)");
            }
        }

        for (int i = 0; i < gcInfo.SlotLifetimes.Length; i++)
        {
            ref readonly SOSGCSlotLifetime s = ref gcInfo.SlotLifetimes[i];
            if (IsStaticUntracked(in s))
            {
                console.Write("Untracked:");
                WriteSlot(in s, "+");
                console.WriteLine();
            }
        }

        bool isInterruptible = gcInfo.InterruptibleRanges.Length > 0;
        if (!isInterruptible)
        {
            int transitionIndex = 0;
            for (int sp = 0; sp < gcInfo.SafePoints.Length; sp++)
            {
                uint spOffset = gcInfo.SafePoints[sp];
                while (transitionIndex < gcInfo.X86Transitions.Length && gcInfo.X86Transitions[transitionIndex].CodeOffset <= spOffset)
                {
                    WriteX86Transition(console, architecture, gcInfo, transitionIndex++);
                }

                console.Write($"{spOffset:x8} is a safepoint: ");
                for (int i = 0; i < gcInfo.SlotLifetimes.Length; i++)
                {
                    ref readonly SOSGCSlotLifetime s = ref gcInfo.SlotLifetimes[i];
                    if (IsStaticUntracked(in s))
                    {
                        continue;
                    }
                    if (spOffset >= s.BeginOffset && spOffset < s.EndOffset)
                    {
                        WriteSlot(in s, "+");
                    }
                }
                console.WriteLine();
            }

            while (transitionIndex < gcInfo.X86Transitions.Length)
            {
                WriteX86Transition(console, architecture, gcInfo, transitionIndex++);
            }
        }
        else
        {
            List<TimelineEvent> events = new(gcInfo.InterruptibleRanges.Length * 2 + gcInfo.SlotLifetimes.Length * 2 + gcInfo.X86Transitions.Length);
            for (int i = 0; i < gcInfo.InterruptibleRanges.Length; i++)
            {
                events.Add(new TimelineEvent(gcInfo.InterruptibleRanges[i].BeginOffset, 0, 0));
                events.Add(new TimelineEvent(gcInfo.InterruptibleRanges[i].EndOffset, 1, 0));
            }
            for (int i = 0; i < gcInfo.SlotLifetimes.Length; i++)
            {
                if (IsStaticUntracked(in gcInfo.SlotLifetimes[i]))
                {
                    continue;
                }
                events.Add(new TimelineEvent(gcInfo.SlotLifetimes[i].BeginOffset, 2, i));
                events.Add(new TimelineEvent(gcInfo.SlotLifetimes[i].EndOffset, 3, i));
            }
            for (int i = 0; i < gcInfo.X86Transitions.Length; i++)
            {
                events.Add(new TimelineEvent(gcInfo.X86Transitions[i].CodeOffset, 4, i));
            }

            events.Sort(static (a, b) =>
            {
                int cmp = a.Offset.CompareTo(b.Offset);
                if (cmp != 0)
                {
                    return cmp;
                }
                cmp = a.Type.CompareTo(b.Type);
                return cmp != 0 ? cmp : a.SlotIndex.CompareTo(b.SlotIndex);
            });

            uint lastOffset = uint.MaxValue;
            foreach (TimelineEvent ev in events)
            {
                switch (ev.Type)
                {
                    case 0:
                        if (lastOffset != uint.MaxValue)
                        {
                            console.WriteLine();
                        }
                        console.WriteLine($"{ev.Offset:x8} interruptible");
                        lastOffset = uint.MaxValue;
                        break;

                    case 1:
                        if (lastOffset != uint.MaxValue)
                        {
                            console.WriteLine();
                        }
                        console.WriteLine($"{ev.Offset:x8} not interruptible");
                        lastOffset = uint.MaxValue;
                        break;

                    case 2:
                        if (ev.Offset != lastOffset)
                        {
                            if (lastOffset != uint.MaxValue)
                            {
                                console.WriteLine();
                            }
                            console.Write($"{ev.Offset:x8}");
                            lastOffset = ev.Offset;
                        }
                        WriteSlot(in gcInfo.SlotLifetimes[ev.SlotIndex], "+");
                        break;

                    case 3:
                        if (ev.Offset != lastOffset)
                        {
                            if (lastOffset != uint.MaxValue)
                            {
                                console.WriteLine();
                            }
                            console.Write($"{ev.Offset:x8}");
                            lastOffset = ev.Offset;
                        }
                        WriteSlot(in gcInfo.SlotLifetimes[ev.SlotIndex], "-");
                        break;

                    case 4:
                        if (lastOffset != uint.MaxValue)
                        {
                            console.WriteLine();
                        }
                        lastOffset = uint.MaxValue;
                        WriteX86Transition(console, architecture, gcInfo, ev.SlotIndex);
                        break;
                }
            }

            if (lastOffset != uint.MaxValue)
            {
                console.WriteLine();
            }
        }
    }

    private static void WriteHeader(IConsoleService console, Architecture architecture, GCInfoData gcInfo)
    {
        SOSGCInfoHeader header = gcInfo.Header;
        console.WriteLine($"Prolog size: {header.PrologSize}");

        if (header.GSCookieIsPresent != 0)
        {
            console.WriteLine($"GS cookie: caller.sp{FormatSignedHex(header.GSCookieStackSlot)}");
            console.WriteLine($"GS cookie valid range: [{header.GSCookieValidRangeStart:x};{header.GSCookieValidRangeEnd:x})");
        }
        else if (gcInfo.HasX86Info && gcInfo.X86Header.GSCookieBase != 0)
        {
            string cookieBase = gcInfo.X86Header.GSCookieBase switch
            {
                1 => "caller.sp",
                2 => "initial.sp",
                _ => "???",
            };
            console.WriteLine($"GS cookie: {cookieBase}{FormatSignedHex(gcInfo.X86Header.GSCookieOffset)}");
            console.WriteLine($"GS cookie valid range: [{gcInfo.X86Header.GSCookieValidRangeStart:x};{gcInfo.X86Header.GSCookieValidRangeEnd:x})");
        }
        else
        {
            console.WriteLine("GS cookie: <none>");
        }

        console.WriteLine(header.PSPSymIsPresent != 0
            ? $"PSPSym: caller.sp{FormatSignedHex(header.PSPSymStackSlot)}"
            : "PSPSym: <none>");

        console.WriteLine(header.GenericsInstContextIsPresent != 0
            ? $"Generics inst context: caller.sp{FormatSignedHex(header.GenericsInstContextStackSlot)}"
            : "Generics inst context: <none>");

        console.WriteLine(header.PSPSymIsPresent != 0
            ? $"PSP slot: caller.sp{FormatSignedHex(header.PSPSymStackSlot)}"
            : "PSP slot: <none>");

        if (header.GenericsInstContextIsPresent != 0)
        {
            string kindStr = header.GenericsInstContextKind switch
            {
                1 => "GENERIC_PARAM_CONTEXT_METHODDESC",
                2 => "GENERIC_PARAM_CONTEXT_METHODHANDLE",
                _ => "GENERIC_PARAM_CONTEXT_THIS",
            };
            console.WriteLine($"GenericInst slot: caller.sp{FormatSignedHex(header.GenericsInstContextStackSlot)} ({kindStr})");
        }
        else
        {
            console.WriteLine("GenericInst slot: <none>");
        }

        console.WriteLine($"Varargs: {(header.IsVarArg != 0 ? 1 : 0)}");
        console.WriteLine(header.StackBaseRegister != 0xFFFFFFFF
            ? $"Frame pointer: {GetRegisterName(architecture, header.StackBaseRegister)}"
            : "Frame pointer: <none>");
        console.WriteLine($"Wants Report Only Leaf: {(header.WantsReportOnlyLeaf != 0 ? 1 : 0)}");
        console.WriteLine($"Size of parameter area: {header.SizeOfStackParameterArea:x}");
        console.WriteLine($"Code size: {header.CodeSize:x}");

        if (gcInfo.HasX86Info)
        {
            WriteX86Header(console, architecture, gcInfo);
        }
    }

    private static void WriteX86Header(IConsoleService console, Architecture architecture, GCInfoData gcInfo)
    {
        SOSGCInfoX86Header header = gcInfo.X86Header;
        console.WriteLine($"X86 epilog size: {header.EpilogSize}, count: {header.EpilogCount}, at end: {header.Flags & 1}");

        StringBuilder saved = new("X86 saved registers:");
        for (uint reg = 0; reg < 8; reg++)
        {
            if ((header.SavedRegisters & (1u << (int)reg)) != 0)
            {
                saved.Append(' ').Append(GetRegisterName(architecture, reg));
            }
        }
        console.WriteLine(saved.ToString());
        console.WriteLine($"X86 argument size: {header.ArgumentSize}, frame size: {header.FrameSize} (bytes)");
        console.WriteLine($"X86 untracked count: {header.UntrackedCount}, VarPtr table size: {header.VarPtrTableSize}");
        console.WriteLine($"X86 flags: {header.Flags:x} (ebp frame={(header.Flags >> 1) & 1}, interruptible={(header.Flags >> 2) & 1}, double align={(header.Flags >> 3) & 1}, security={(header.Flags >> 4) & 1}, handlers={(header.Flags >> 5) & 1}, localloc={(header.Flags >> 6) & 1}, EnC={(header.Flags >> 7) & 1}, profiler callbacks={(header.Flags >> 8) & 1}, async={(header.Flags >> 9) & 1})");
        console.WriteLine($"X86 synchronization range: [{header.SyncStartOffset:x};{header.SyncEndOffset:x}), no-GC regions: {header.NoGCRegionCount}");
        if ((header.Flags & 1024) != 0)
        {
            console.WriteLine($"X86 argument table offset: {header.ArgumentTableOffset:x}");
        }
        console.WriteLine($"X86 return kind: {header.ReturnKind}, reverse P/Invoke offset: {header.ReversePInvokeOffset:x}");

        StringBuilder epilogs = new("X86 epilog offsets:");
        foreach (uint offset in gcInfo.X86Epilogs)
        {
            epilogs.Append($" {offset:x}");
        }
        console.WriteLine(epilogs.ToString());
    }

    private static void WriteX86Transition(IConsoleService console, Architecture architecture, GCInfoData gcInfo, int index)
    {
        SOSGCInfoX86Transition t = gcInfo.X86Transitions[index];
        switch (t.Kind)
        {
            case 2:
                if ((gcInfo.X86Header.Flags & 2) != 0)
                {
                    if ((t.Flags & 2) != 0)
                    {
                        console.WriteLine($"{t.CodeOffset:x8} push pointer arg {t.ArgumentOffset}{((t.Flags & 1) != 0 ? " (interior)" : "")}{((t.Flags & 4) != 0 ? " (this)" : "")}");
                    }
                    else
                    {
                        console.WriteLine($"{t.CodeOffset:x8} push non-pointer arg");
                    }
                }
                else
                {
                    console.WriteLine($"{t.CodeOffset:x8} push {t.StackDepthChange} bytes{((t.Flags & 2) != 0 ? " (pointer)" : " (non-pointer)")}{((t.Flags & 1) != 0 ? " (interior)" : "")}{((t.Flags & 4) != 0 ? " (this)" : "")}");
                }
                break;

            case 3:
                if ((gcInfo.X86Header.Flags & 2) != 0)
                {
                    console.WriteLine($"{t.CodeOffset:x8} pop {t.ArgumentOffset} args");
                }
                else
                {
                    console.WriteLine($"{t.CodeOffset:x8} pop {-t.StackDepthChange} bytes");
                }
                break;

            case 4:
                console.WriteLine($"{t.CodeOffset:x8} kill {t.ArgumentOffset} pointer args");
                break;

            case 5:
                console.WriteLine($"{t.CodeOffset:x8} stack depth delta: {t.StackDepthChange} bytes");
                break;

            case 6:
                console.WriteLine($"{t.CodeOffset:x8} this in {GetRegisterName(architecture, t.RegisterNumber)}");
                break;

            default:
                if ((t.Flags & 4) != 0)
                {
                    string reg = t.RegisterNumber != 0xFFFFFFFF ? GetRegisterName(architecture, t.RegisterNumber) : "pushed argument";
                    console.WriteLine($"{t.CodeOffset:x8} this in {reg}");
                }
                break;
        }
    }

    private static string FormatSignedHex(int offset) =>
        offset >= 0 ? $"+{offset:x}" : $"-{unchecked(0u - (uint)offset):x}";

    private readonly record struct TimelineEvent(uint Offset, int Type, int SlotIndex);
}
