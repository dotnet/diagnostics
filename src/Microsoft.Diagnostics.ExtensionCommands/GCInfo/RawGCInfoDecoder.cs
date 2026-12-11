// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader;
using Microsoft.Diagnostics.DataContractReader.Contracts;
using Microsoft.Diagnostics.DataContractReader.Contracts.GCInfoHelpers;
using Microsoft.Diagnostics.DataContractReader.Contracts.GCInfoHelpers.X86;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

/// <summary>
/// Raw GCInfo blob decoder backed by cDAC's <see cref="GcInfoDecoder{TTraits}"/> and <see cref="X86GCInfo"/>,
/// formatted through <see cref="GCInfoFormatter"/>.
/// </summary>
internal static class RawGCInfoDecoder
{
    public static bool TryDump(
        IConsoleService console,
        IMemoryService memory,
        ITarget target,
        IRuntime runtimeInfo,
        DacpCodeHeaderData codeHeader,
        out string? error,
        bool printHeader = true)
    {
        error = null;
        ulong methodSize = codeHeader.MethodSize;
        if (methodSize > ((ulong)int.MaxValue - 40) / 2)
        {
            error = "<integer overflow>";
            return false;
        }

        int tableSize = (int)(methodSize * 2 + 40);
        byte[] table = new byte[tableSize];
        ulong gcInfoTargetAddr = SOS.Hosting.Interop.ClrDataAddressHelpers.ToTargetAddress(codeHeader.GCInfo, memory.PointerSize);
        if (!memory.ReadMemory(gcInfoTargetAddr, table, out int bytesRead) || bytesRead == 0)
        {
            bool upperCase = target.OperatingSystem == OSPlatform.Windows;
            error = $"Could not read memory {DacCommandHelpers.FormatDacAddress(codeHeader.GCInfo, memory.PointerSize, upperCase)}";
            return false;
        }

        uint gcInfoVersion = runtimeInfo.RuntimeVersion?.Major switch
        {
            >= 11 => 5,
            >= 10 => 4,
            _ => 3,
        };

        Dump(console, target.Architecture, table.AsSpan(0, bytesRead), gcInfoVersion, printHeader);
        return true;
    }

    public static void Dump(IConsoleService console, Architecture architecture, ReadOnlySpan<byte> table, uint gcVersion, bool printHeader = true)
    {
        if (table.IsEmpty)
        {
            return;
        }

        Target target = new(table.ToArray(), architecture);
        IGCInfoDecoder? decoder = architecture switch
        {
            Architecture.X86 => null, // constructed inside try because constructor parses the x86 header
            Architecture.X64 => new GcInfoDecoder<AMD64GCInfoTraits>(target, TargetPointer.Null, gcVersion),
            Architecture.Arm64 => new GcInfoDecoder<ARM64GCInfoTraits>(target, TargetPointer.Null, gcVersion),
            Architecture.Arm => new GcInfoDecoder<ARMGCInfoTraits>(target, TargetPointer.Null, gcVersion),
            Architecture.LoongArch64 => new GcInfoDecoder<LoongArch64GCInfoTraits>(target, TargetPointer.Null, gcVersion),
            (Architecture)9 => new GcInfoDecoder<RISCV64GCInfoTraits>(target, TargetPointer.Null, gcVersion),
            _ => null,
        };

        if (decoder is null && architecture != Architecture.X86)
        {
            console.WriteLine($"Unsupported architecture for GCInfo: {architecture}");
            return;
        }

        GCInfoData data;
        try
        {
            decoder ??= new X86GCInfo(target, TargetPointer.Null, gcVersion);
            data = BuildGCInfoData(decoder);
        }
        catch (Exception ex) when (ex is TruncatedGCInfoException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidOperationException or OverflowException)
        {
            console.WriteLine("<truncated GC info>");
            return;
        }

        GCInfoFormatter.Write(console, architecture, data, printHeader);
    }

    private static unsafe GCInfoData BuildGCInfoData(IGCInfoDecoder decoder)
    {
        GCInfoHeader info = decoder.GetHeader();
        SpecialSlot? gsCookie = info.GSCookie is { Base: SpecialSlotBase.CallerStackPointer } ? info.GSCookie : null;
        SOSGCInfoHeader header = new()
        {
            SizeOf = (uint)sizeof(SOSGCInfoHeader),
            GcInfoVersion = info.Version,
            CodeSize = info.CodeSize,
            PrologSize = info.PrologSize,
            StackBaseRegister = info.StackBaseRegister,
            SizeOfStackParameterArea = info.SizeOfStackParameterArea,
            IsVarArg = info.IsVarArg ? 1 : 0,
            WantsReportOnlyLeaf = info.WantsReportOnlyLeaf ? 1 : 0,
            HasTailCalls = info.HasTailCalls ? 1 : 0,
            GSCookieIsPresent = gsCookie.HasValue ? 1 : 0,
            GSCookieStackSlot = gsCookie?.SpOffset ?? 0,
            GSCookieValidRangeStart = gsCookie.HasValue ? info.GSCookieValidRangeStart : 0,
            GSCookieValidRangeEnd = gsCookie.HasValue ? info.GSCookieValidRangeEnd : 0,
            PSPSymIsPresent = info.PSPSym.HasValue ? 1 : 0,
            PSPSymStackSlot = info.PSPSym?.SpOffset ?? 0,
            GenericsInstContextIsPresent = info.GenericsInstContext.HasValue ? 1 : 0,
            GenericsInstContextStackSlot = info.GenericsInstContext?.SpOffset ?? 0,
            GenericsInstContextKind = info.GenericsInstContextKind switch
            {
                GenericsContextKind.MethodDesc => 1,
                GenericsContextKind.MethodHandle => 2,
                _ => 0,
            },
        };

        IReadOnlyList<InterruptibleRange> rawRanges = decoder is X86GCInfo { Header.Interruptible: false }
            ? Array.Empty<InterruptibleRange>()
            : decoder.GetInterruptibleRanges();
        SOSCodeRange[] ranges = new SOSCodeRange[rawRanges.Count];
        for (int i = 0; i < rawRanges.Count; i++)
        {
            ranges[i] = new SOSCodeRange
            {
                BeginOffset = rawRanges[i].StartOffset,
                EndOffset = rawRanges[i].EndOffset,
            };
        }

        IReadOnlyList<uint> rawSafePoints = decoder.GetSafePoints();
        uint[] safePoints = new uint[rawSafePoints.Count];
        for (int i = 0; i < rawSafePoints.Count; i++)
        {
            safePoints[i] = rawSafePoints[i];
        }

        IReadOnlyList<GCSlotLifetime> rawLifetimes = decoder.GetSlotLifetimes();
        SOSGCSlotLifetime[] lifetimes = new SOSGCSlotLifetime[rawLifetimes.Count];
        for (int i = 0; i < rawLifetimes.Count; i++)
        {
            GCSlotLifetime slot = rawLifetimes[i];
            lifetimes[i] = new SOSGCSlotLifetime
            {
                BeginOffset = slot.BeginOffset,
                EndOffset = slot.EndOffset,
                IsRegister = slot.IsRegister ? 1 : 0,
                RegisterNumber = slot.RegisterNumber,
                SpOffset = slot.SpOffset,
                // Contract caller-SP/SP/frame bases (0/1/2) map to Interface18's 2/0/1.
                BaseRegister = slot.IsRegister ? 0u : slot.BaseRegister switch
                {
                    0 => 2u,
                    1 => 0u,
                    2 => 1u,
                    _ => throw new InvalidOperationException($"Unexpected GC stack slot base {slot.BaseRegister}."),
                },
                GcFlags = slot.GcFlags,
            };
        }

        bool hasX86 = false;
        SOSGCInfoX86Header x86Header = default;
        uint[] x86Epilogs = [];
        SOSGCInfoX86Transition[] x86Transitions = [];

        if (decoder is X86GCInfo x86)
        {
            X86GCInfoHeader x86Info = x86.GetX86Header();
            SpecialSlot? x86GsCookie = info.GSCookie;
            x86Header = new SOSGCInfoX86Header
            {
                SizeOf = (uint)sizeof(SOSGCInfoX86Header),
                EpilogSize = x86Info.EpilogSize,
                EpilogCount = x86Info.EpilogCount,
                SavedRegisters = x86Info.SavedRegisters,
                Flags = x86Info.Flags,
                ArgumentSize = x86Info.ArgumentSize,
                FrameSize = x86Info.FrameSize,
                UntrackedCount = x86Info.UntrackedCount,
                VarPtrTableSize = x86Info.VarPtrTableSize,
                SyncStartOffset = x86Info.SyncStartOffset,
                SyncEndOffset = x86Info.SyncEndOffset,
                NoGCRegionCount = x86Info.NoGCRegionCount,
                ArgumentTableOffset = x86Info.ArgumentTableOffset,
                ReturnKind = x86Info.ReturnKind,
                ReversePInvokeOffset = x86Info.ReversePInvokeOffset,
                GSCookieBase = x86GsCookie?.Base switch
                {
                    null => 0u,
                    SpecialSlotBase.CallerStackPointer => 1u,
                    SpecialSlotBase.InitialStackPointer => 2u,
                    _ => 0u,
                },
                GSCookieOffset = x86GsCookie?.SpOffset ?? 0,
                GSCookieValidRangeStart = x86GsCookie.HasValue ? info.GSCookieValidRangeStart : 0,
                GSCookieValidRangeEnd = x86GsCookie.HasValue ? info.GSCookieValidRangeEnd : 0,
            };

            x86Epilogs = new uint[x86.Header.Epilogs.Length];
            for (int i = 0; i < x86Epilogs.Length; i++)
            {
                x86Epilogs[i] = checked((uint)x86.Header.Epilogs[i]);
            }

            IReadOnlyList<X86GCTransition> rawTransitions = x86.GetX86Transitions();
            x86Transitions = new SOSGCInfoX86Transition[rawTransitions.Count];
            for (int i = 0; i < rawTransitions.Count; i++)
            {
                X86GCTransition t = rawTransitions[i];
                x86Transitions[i] = new SOSGCInfoX86Transition
                {
                    CodeOffset = t.CodeOffset,
                    Kind = (uint)t.Kind,
                    StackDepthChange = t.StackDepthChange,
                    RegisterNumber = t.RegisterNumber,
                    ArgumentOffset = t.ArgumentOffset,
                    Count = t.Count,
                    Flags = t.Flags,
                };
            }

            hasX86 = true;
        }

        return new GCInfoData
        {
            Header = header,
            InterruptibleRanges = ranges,
            SlotLifetimes = lifetimes,
            SafePoints = safePoints,
            HasX86Info = hasX86,
            X86Header = x86Header,
            X86Epilogs = x86Epilogs,
            X86Transitions = x86Transitions,
        };
    }
}
