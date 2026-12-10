// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

/// <summary>
/// Legacy raw-blob GCInfo decoder for runtimes without ISOSDacInterface18 (e.g. .NET 10, .NET Framework)
/// and for explicit <c>gcinfo -legacy</c> invocations.
/// </summary>
internal static class LegacyGCInfoDumper
{
    private const uint NoStackBaseRegister = 0xFFFFFFFF;
    private const int NoSpecialSlot = -1;
    private const int PointerSizeEncBase = 3;
    private const int LiveStateRleRunEncBase = 2;
    private const int LiveStateRleSkipEncBase = 4;
    private const uint NumNormCodeOffsetsPerChunk = 64;
    private const int NumNormCodeOffsetsPerChunkLog2 = 6;

    [Flags]
    private enum HeaderFlags : uint
    {
        IsVarArg = 0x1,
        HasSecurityObject = 0x2,
        HasGsCookie = 0x4,
        HasPspSym = 0x8,
        GenericsInstContextMask = 0x30,
        GenericsInstContextNone = 0x00,
        GenericsInstContextMt = 0x10,
        GenericsInstContextMd = 0x20,
        GenericsInstContextThis = 0x30,
        HasStackBaseRegister = 0x40,
        WantsReportOnlyLeaf = 0x80,
        HasEditAndContinueInfo = 0x100,
        HasReversePInvokeFrame = 0x200,
    }

    private readonly record struct SlotDesc(bool IsRegister, uint RegisterNumber, int SpOffset, uint BaseRegister, uint GcFlags);

    private readonly record struct Traits(
        Func<uint, uint> DenormalizeStackBaseRegister,
        int CodeShift,
        int StackSlotShift,
        int StackAreaShift,
        int GenericsInstContextStackSlotEncBase,
        int GsCookieStackSlotEncBase,
        int CodeLengthEncBase,
        int StackBaseRegisterEncBase,
        int SizeOfStackAreaEncBase,
        int SizeOfEnCPreservedAreaEncBase,
        int SizeOfEnCFixedStackFrameEncBase,
        int ReversePInvokeFrameEncBase,
        int NumRegistersEncBase,
        int NumStackSlotsEncBase,
        int NumUntrackedSlotsEncBase,
        int NormPrologSizeEncBase,
        int NormEpilogSizeEncBase,
        int InterruptibleRangeDelta1EncBase,
        int InterruptibleRangeDelta2EncBase,
        int RegisterEncBase,
        int RegisterDeltaEncBase,
        int StackSlotEncBase,
        int StackSlotDeltaEncBase,
        int NumSafePointsEncBase,
        int NumInterruptibleRangesEncBase,
        int ReturnKindFatBits,
        int PspSymStackSlotEncBase,
        int SecurityObjectStackSlotEncBase);

    private static Traits? GetTraits(Architecture architecture) => architecture switch
    {
        Architecture.X64 => new Traits(
            DenormalizeStackBaseRegister: static r => r ^ 5u,
            CodeShift: 0, StackSlotShift: 3, StackAreaShift: 3,
            GenericsInstContextStackSlotEncBase: 6, GsCookieStackSlotEncBase: 6, CodeLengthEncBase: 8,
            StackBaseRegisterEncBase: 3, SizeOfStackAreaEncBase: 3, SizeOfEnCPreservedAreaEncBase: 4,
            SizeOfEnCFixedStackFrameEncBase: 0, ReversePInvokeFrameEncBase: 6,
            NumRegistersEncBase: 2, NumStackSlotsEncBase: 2, NumUntrackedSlotsEncBase: 1,
            NormPrologSizeEncBase: 5, NormEpilogSizeEncBase: 3,
            InterruptibleRangeDelta1EncBase: 6, InterruptibleRangeDelta2EncBase: 6,
            RegisterEncBase: 3, RegisterDeltaEncBase: 2, StackSlotEncBase: 6, StackSlotDeltaEncBase: 4,
            NumSafePointsEncBase: 2, NumInterruptibleRangesEncBase: 1,
            ReturnKindFatBits: 4, PspSymStackSlotEncBase: 6, SecurityObjectStackSlotEncBase: 6),

        Architecture.Arm64 => new Traits(
            DenormalizeStackBaseRegister: static r => r ^ 29u,
            CodeShift: 2, StackSlotShift: 3, StackAreaShift: 3,
            GenericsInstContextStackSlotEncBase: 6, GsCookieStackSlotEncBase: 6, CodeLengthEncBase: 8,
            StackBaseRegisterEncBase: 2, SizeOfStackAreaEncBase: 3, SizeOfEnCPreservedAreaEncBase: 4,
            SizeOfEnCFixedStackFrameEncBase: 4, ReversePInvokeFrameEncBase: 6,
            NumRegistersEncBase: 3, NumStackSlotsEncBase: 2, NumUntrackedSlotsEncBase: 1,
            NormPrologSizeEncBase: 5, NormEpilogSizeEncBase: 3,
            InterruptibleRangeDelta1EncBase: 6, InterruptibleRangeDelta2EncBase: 6,
            RegisterEncBase: 3, RegisterDeltaEncBase: 2, StackSlotEncBase: 6, StackSlotDeltaEncBase: 4,
            NumSafePointsEncBase: 3, NumInterruptibleRangesEncBase: 1,
            ReturnKindFatBits: 4, PspSymStackSlotEncBase: 6, SecurityObjectStackSlotEncBase: 6),

        Architecture.Arm => new Traits(
            DenormalizeStackBaseRegister: static r => (r ^ 7u) + 4,
            CodeShift: 1, StackSlotShift: 2, StackAreaShift: 2,
            GenericsInstContextStackSlotEncBase: 5, GsCookieStackSlotEncBase: 5, CodeLengthEncBase: 7,
            StackBaseRegisterEncBase: 1, SizeOfStackAreaEncBase: 3, SizeOfEnCPreservedAreaEncBase: 3,
            SizeOfEnCFixedStackFrameEncBase: 0, ReversePInvokeFrameEncBase: 5,
            NumRegistersEncBase: 2, NumStackSlotsEncBase: 3, NumUntrackedSlotsEncBase: 3,
            NormPrologSizeEncBase: 5, NormEpilogSizeEncBase: 3,
            InterruptibleRangeDelta1EncBase: 4, InterruptibleRangeDelta2EncBase: 6,
            RegisterEncBase: 2, RegisterDeltaEncBase: 1, StackSlotEncBase: 6, StackSlotDeltaEncBase: 4,
            NumSafePointsEncBase: 3, NumInterruptibleRangesEncBase: 2,
            ReturnKindFatBits: 2, PspSymStackSlotEncBase: 5, SecurityObjectStackSlotEncBase: 5),

        (Architecture)6 /* LoongArch64 */ => new Traits(
            DenormalizeStackBaseRegister: static r => r == 0 ? 22u : 3u,
            CodeShift: 2, StackSlotShift: 3, StackAreaShift: 3,
            GenericsInstContextStackSlotEncBase: 6, GsCookieStackSlotEncBase: 6, CodeLengthEncBase: 8,
            StackBaseRegisterEncBase: 2, SizeOfStackAreaEncBase: 3, SizeOfEnCPreservedAreaEncBase: 4,
            SizeOfEnCFixedStackFrameEncBase: 0, ReversePInvokeFrameEncBase: 6,
            NumRegistersEncBase: 3, NumStackSlotsEncBase: 2, NumUntrackedSlotsEncBase: 1,
            NormPrologSizeEncBase: 5, NormEpilogSizeEncBase: 3,
            InterruptibleRangeDelta1EncBase: 6, InterruptibleRangeDelta2EncBase: 6,
            RegisterEncBase: 3, RegisterDeltaEncBase: 2, StackSlotEncBase: 6, StackSlotDeltaEncBase: 4,
            NumSafePointsEncBase: 3, NumInterruptibleRangesEncBase: 1,
            ReturnKindFatBits: 4, PspSymStackSlotEncBase: 6, SecurityObjectStackSlotEncBase: 6),

        (Architecture)9 /* RiscV64 */ => new Traits(
            DenormalizeStackBaseRegister: static r => r == 0 ? 8u : 2u,
            CodeShift: 1, StackSlotShift: 3, StackAreaShift: 3,
            GenericsInstContextStackSlotEncBase: 6, GsCookieStackSlotEncBase: 6, CodeLengthEncBase: 8,
            StackBaseRegisterEncBase: 2, SizeOfStackAreaEncBase: 3, SizeOfEnCPreservedAreaEncBase: 4,
            SizeOfEnCFixedStackFrameEncBase: 4, ReversePInvokeFrameEncBase: 6,
            NumRegistersEncBase: 3, NumStackSlotsEncBase: 2, NumUntrackedSlotsEncBase: 1,
            NormPrologSizeEncBase: 5, NormEpilogSizeEncBase: 3,
            InterruptibleRangeDelta1EncBase: 6, InterruptibleRangeDelta2EncBase: 6,
            RegisterEncBase: 3, RegisterDeltaEncBase: 2, StackSlotEncBase: 6, StackSlotDeltaEncBase: 4,
            NumSafePointsEncBase: 3, NumInterruptibleRangesEncBase: 1,
            ReturnKindFatBits: 4, PspSymStackSlotEncBase: 6, SecurityObjectStackSlotEncBase: 6),

        _ => null,
    };

    public static void Dump(IConsoleService console, Architecture architecture, ReadOnlySpan<byte> table, uint gcVersion)
    {
        if (architecture == Architecture.X86)
        {
            LegacyX86GCInfoDumper.Dump(console, table, gcVersion);
            return;
        }

        if (GetTraits(architecture) is not Traits t)
        {
            console.WriteLine($"Unsupported architecture for GCInfo: {architecture}");
            return;
        }

        GCInfoData data = Decode(architecture, t, table, gcVersion);
        GCInfoFormatter.Write(console, architecture, data);
    }

    private static GCInfoData Decode(Architecture architecture, Traits t, ReadOnlySpan<byte> table, uint gcVersion)
    {
        BitReader reader = new(table);
        bool isLegacyFormat = gcVersion < 4;
        bool hasReturnKind = gcVersion < 4;

        bool slimHeader = reader.ReadBits(1) == 0;
        HeaderFlags headerFlags;
        uint stackBaseRegister;
        uint codeLength;
        uint validRangeStart = 0;
        uint validRangeEnd = 0;
        int gsCookieStackSlot = NoSpecialSlot;
        int pspSymStackSlot = NoSpecialSlot;
        int genericsInstContextStackSlot = NoSpecialSlot;
        uint fixedStackParameterScratchArea = 0;
        uint numSafePoints;
        uint numInterruptibleRanges;

        if (slimHeader)
        {
            if (reader.ReadBits(1) != 0)
            {
                headerFlags = HeaderFlags.HasStackBaseRegister;
                stackBaseRegister = t.DenormalizeStackBaseRegister(0);
            }
            else
            {
                headerFlags = default;
                stackBaseRegister = NoStackBaseRegister;
            }

            if (hasReturnKind)
            {
                _ = reader.ReadBits(2);
            }

            codeLength = reader.DecodeVarLengthUnsigned(t.CodeLengthEncBase) << t.CodeShift;
            numSafePoints = reader.DecodeVarLengthUnsigned(t.NumSafePointsEncBase);
            numInterruptibleRanges = 0;
        }
        else
        {
            int numFlagBits = gcVersion == 1 ? 9 : 10;
            headerFlags = (HeaderFlags)reader.ReadBits(numFlagBits);

            if (hasReturnKind)
            {
                _ = reader.ReadBits(t.ReturnKindFatBits);
            }

            codeLength = reader.DecodeVarLengthUnsigned(t.CodeLengthEncBase) << t.CodeShift;
            bool hasLegacySecurityObject = isLegacyFormat && (headerFlags & HeaderFlags.HasSecurityObject) != 0;

            if ((headerFlags & HeaderFlags.HasGsCookie) != 0)
            {
                uint normCodeLength = codeLength >> t.CodeShift;
                uint normPrologSize = reader.DecodeVarLengthUnsigned(t.NormPrologSizeEncBase) + 1;
                uint normEpilogSize = reader.DecodeVarLengthUnsigned(t.NormEpilogSizeEncBase);
                validRangeStart = normPrologSize << t.CodeShift;
                validRangeEnd = (normCodeLength - normEpilogSize) << t.CodeShift;
            }
            else if ((headerFlags & HeaderFlags.GenericsInstContextMask) != HeaderFlags.GenericsInstContextNone || hasLegacySecurityObject)
            {
                uint normPrologSize = reader.DecodeVarLengthUnsigned(t.NormPrologSizeEncBase) + 1;
                validRangeStart = normPrologSize << t.CodeShift;
                validRangeEnd = validRangeStart + 1;
            }

            if (hasLegacySecurityObject)
            {
                _ = reader.DecodeVarLengthSigned(t.SecurityObjectStackSlotEncBase);
            }

            if ((headerFlags & HeaderFlags.HasGsCookie) != 0)
            {
                gsCookieStackSlot = reader.DecodeVarLengthSigned(t.GsCookieStackSlotEncBase) << t.StackSlotShift;
            }

            if (isLegacyFormat && (headerFlags & HeaderFlags.HasPspSym) != 0)
            {
                pspSymStackSlot = reader.DecodeVarLengthSigned(t.PspSymStackSlotEncBase) << t.StackSlotShift;
            }

            if ((headerFlags & HeaderFlags.GenericsInstContextMask) != HeaderFlags.GenericsInstContextNone)
            {
                genericsInstContextStackSlot = reader.DecodeVarLengthSigned(t.GenericsInstContextStackSlotEncBase) << t.StackSlotShift;
            }

            stackBaseRegister = (headerFlags & HeaderFlags.HasStackBaseRegister) != 0
                ? t.DenormalizeStackBaseRegister(reader.DecodeVarLengthUnsigned(t.StackBaseRegisterEncBase))
                : NoStackBaseRegister;

            if ((headerFlags & HeaderFlags.HasEditAndContinueInfo) != 0)
            {
                _ = reader.DecodeVarLengthUnsigned(t.SizeOfEnCPreservedAreaEncBase);
                if (architecture == Architecture.Arm64)
                {
                    _ = reader.DecodeVarLengthUnsigned(t.SizeOfEnCFixedStackFrameEncBase);
                }
            }

            if ((headerFlags & HeaderFlags.HasReversePInvokeFrame) != 0)
            {
                _ = reader.DecodeVarLengthSigned(t.ReversePInvokeFrameEncBase);
            }

            fixedStackParameterScratchArea = reader.DecodeVarLengthUnsigned(t.SizeOfStackAreaEncBase) << t.StackAreaShift;
            numSafePoints = reader.DecodeVarLengthUnsigned(t.NumSafePointsEncBase);
            numInterruptibleRanges = reader.DecodeVarLengthUnsigned(t.NumInterruptibleRangesEncBase);
        }

        // Decode safe points
        int numBitsPerSafePointOffset = CeilOfLog2(codeLength >> t.CodeShift);
        uint[] safePoints = new uint[numSafePoints];
        for (uint i = 0; i < numSafePoints; i++)
        {
            uint offset = (uint)reader.ReadBits(numBitsPerSafePointOffset) << t.CodeShift;
            safePoints[i] = isLegacyFormat ? offset + 1 : offset;
        }

        // Decode interruptible ranges
        SOSCodeRange[] interruptibleRanges = new SOSCodeRange[numInterruptibleRanges];
        uint lastStopNorm = 0;
        for (uint i = 0; i < numInterruptibleRanges; i++)
        {
            uint normStartDelta = reader.DecodeVarLengthUnsigned(t.InterruptibleRangeDelta1EncBase);
            uint normStopDelta = reader.DecodeVarLengthUnsigned(t.InterruptibleRangeDelta2EncBase) + 1;
            uint startNorm = lastStopNorm + normStartDelta;
            uint stopNorm = startNorm + normStopDelta;
            interruptibleRanges[i] = new SOSCodeRange
            {
                BeginOffset = startNorm << t.CodeShift,
                EndOffset = stopNorm << t.CodeShift,
            };
            lastStopNorm = stopNorm;
        }

        // Decode slot table
        uint numRegisters = reader.ReadBits(1) != 0 ? reader.DecodeVarLengthUnsigned(t.NumRegistersEncBase) : 0;
        uint numStackSlots = 0;
        uint numUntrackedSlots = 0;
        if (reader.ReadBits(1) != 0)
        {
            numStackSlots = reader.DecodeVarLengthUnsigned(t.NumStackSlotsEncBase);
            numUntrackedSlots = reader.DecodeVarLengthUnsigned(t.NumUntrackedSlotsEncBase);
        }

        uint numTracked = numRegisters + numStackSlots;
        List<SlotDesc> slots = new((int)(numTracked + numUntrackedSlots));

        if (numRegisters > 0)
        {
            uint regNum = reader.DecodeVarLengthUnsigned(t.RegisterEncBase);
            uint flags = (uint)reader.ReadBits(2);
            slots.Add(new SlotDesc(true, regNum, 0, 0, flags));
            for (int i = 1; i < numRegisters; i++)
            {
                if (flags != 0)
                {
                    regNum = reader.DecodeVarLengthUnsigned(t.RegisterEncBase);
                    flags = (uint)reader.ReadBits(2);
                }
                else
                {
                    regNum += reader.DecodeVarLengthUnsigned(t.RegisterDeltaEncBase) + 1;
                }
                slots.Add(new SlotDesc(true, regNum, 0, 0, flags));
            }
        }

        DecodeStackSlots(ref reader, t, numStackSlots, slots, isUntracked: false);
        DecodeStackSlots(ref reader, t, numUntrackedSlots, slots, isUntracked: true);

        // Decode slot lifetimes
        List<SOSGCSlotLifetime> lifetimes = [];
        for (int i = (int)numTracked; i < slots.Count; i++)
        {
            SlotDesc s = slots[i];
            lifetimes.Add(new SOSGCSlotLifetime
            {
                BeginOffset = 0,
                EndOffset = codeLength,
                IsRegister = 0,
                SpOffset = s.SpOffset,
                BaseRegister = s.BaseRegister,
                GcFlags = s.GcFlags | 4u,
            });
        }

        if (numTracked > 0)
        {
            if (numInterruptibleRanges == 0 && numSafePoints > 0)
            {
                DecodeSafePointLifetimes(ref reader, safePoints, slots, numTracked, lifetimes);
            }
            else if (numInterruptibleRanges > 0)
            {
                DecodeInterruptibleLifetimes(ref reader, t, interruptibleRanges, numSafePoints, slots, numTracked, codeLength, lifetimes);
            }
        }

        uint genericsKind = (headerFlags & HeaderFlags.GenericsInstContextMask) switch
        {
            HeaderFlags.GenericsInstContextMd => 1,
            HeaderFlags.GenericsInstContextMt => 2,
            _ => 0,
        };

        bool flag80Set = (headerFlags & HeaderFlags.WantsReportOnlyLeaf) != 0;
        bool wantsReportOnlyLeaf = architecture == Architecture.X64 && gcVersion < 4 ? flag80Set : true;
        bool hasTailCalls = architecture != Architecture.X64 && flag80Set;

        SOSGCInfoHeader header = new()
        {
            GcInfoVersion = gcVersion,
            CodeSize = codeLength,
            PrologSize = validRangeStart,
            StackBaseRegister = stackBaseRegister,
            SizeOfStackParameterArea = fixedStackParameterScratchArea,
            IsVarArg = (headerFlags & HeaderFlags.IsVarArg) != 0 ? 1 : 0,
            WantsReportOnlyLeaf = wantsReportOnlyLeaf ? 1 : 0,
            HasTailCalls = hasTailCalls ? 1 : 0,
            GSCookieIsPresent = gsCookieStackSlot != NoSpecialSlot ? 1 : 0,
            GSCookieStackSlot = gsCookieStackSlot != NoSpecialSlot ? gsCookieStackSlot : 0,
            GSCookieValidRangeStart = gsCookieStackSlot != NoSpecialSlot ? validRangeStart : 0,
            GSCookieValidRangeEnd = gsCookieStackSlot != NoSpecialSlot ? validRangeEnd : 0,
            PSPSymIsPresent = pspSymStackSlot != NoSpecialSlot ? 1 : 0,
            PSPSymStackSlot = pspSymStackSlot != NoSpecialSlot ? pspSymStackSlot : 0,
            GenericsInstContextIsPresent = genericsInstContextStackSlot != NoSpecialSlot ? 1 : 0,
            GenericsInstContextStackSlot = genericsInstContextStackSlot != NoSpecialSlot ? genericsInstContextStackSlot : 0,
            GenericsInstContextKind = genericsKind,
        };

        return new GCInfoData
        {
            Header = header,
            InterruptibleRanges = interruptibleRanges,
            SlotLifetimes = lifetimes.ToArray(),
            SafePoints = safePoints,
        };
    }

    private static void DecodeStackSlots(ref BitReader reader, Traits t, uint count, List<SlotDesc> slots, bool isUntracked)
    {
        if (count == 0)
        {
            return;
        }

        uint spBase = ConvertBase((uint)reader.ReadBits(2));
        int normOffset = reader.DecodeVarLengthSigned(t.StackSlotEncBase);
        int spOffset = normOffset << t.StackSlotShift;
        uint flags = (uint)reader.ReadBits(2);
        slots.Add(new SlotDesc(false, 0, spOffset, spBase, isUntracked ? flags | 4u : flags));

        for (int i = 1; i < count; i++)
        {
            spBase = ConvertBase((uint)reader.ReadBits(2));
            if (flags != 0)
            {
                normOffset = reader.DecodeVarLengthSigned(t.StackSlotEncBase);
                spOffset = normOffset << t.StackSlotShift;
                flags = (uint)reader.ReadBits(2);
            }
            else
            {
                normOffset += (int)reader.DecodeVarLengthUnsigned(t.StackSlotDeltaEncBase);
                spOffset = normOffset << t.StackSlotShift;
            }
            slots.Add(new SlotDesc(false, 0, spOffset, spBase, isUntracked ? flags | 4u : flags));
        }
    }

    // Map GcStackSlotBase (0=CallerSp, 1=Sp, 2=FrameReg) -> SOSGCSlotLifetime.BaseRegister (0=Sp, 1=FrameReg, 2=CallerSp)
    private static uint ConvertBase(uint encodedBase) => encodedBase switch
    {
        0 => 2,
        1 => 0,
        2 => 1,
        _ => 3,
    };

    private static void DecodeSafePointLifetimes(
        ref BitReader reader,
        uint[] safePoints,
        List<SlotDesc> slots,
        uint numTracked,
        List<SOSGCSlotLifetime> lifetimes)
    {
        bool indirect = reader.ReadBits(1) != 0;
        uint numBitsPerOffset = indirect ? reader.DecodeVarLengthUnsigned(PointerSizeEncBase) : 0;
        int tablePos = reader.BitOffset;

        bool[] prevLive = new bool[numTracked];
        bool[] curLive = new bool[numTracked];
        uint[] liveStart = new uint[numTracked];

        for (int sp = 0; sp < safePoints.Length; sp++)
        {
            Array.Clear(curLive);
            if (indirect)
            {
                BitReader offsetReader = reader.At(tablePos + (int)(sp * numBitsPerOffset));
                uint liveOffset = (uint)offsetReader.ReadBits((int)numBitsPerOffset);
                int liveStatesStart = (int)(((uint)tablePos + (uint)safePoints.Length * numBitsPerOffset + 7u) & ~7u);
                BitReader stateReader = reader.At(liveStatesStart + (int)liveOffset);
                if (stateReader.ReadBits(1) != 0)
                {
                    ReadRleBitVector(ref stateReader, numTracked, curLive);
                }
                else
                {
                    for (int si = 0; si < numTracked; si++)
                    {
                        curLive[si] = stateReader.ReadBits(1) != 0;
                    }
                }
            }
            else
            {
                BitReader stateReader = reader.At(tablePos + (int)(sp * numTracked));
                for (int si = 0; si < numTracked; si++)
                {
                    curLive[si] = stateReader.ReadBits(1) != 0;
                }
            }

            uint spOffset = safePoints[sp];
            for (int si = 0; si < numTracked; si++)
            {
                if (curLive[si] && !prevLive[si])
                {
                    liveStart[si] = spOffset;
                }
                else if (!curLive[si] && prevLive[si])
                {
                    EmitLifetime(slots[si], liveStart[si], safePoints[sp - 1] + 1, lifetimes);
                }
            }
            Array.Copy(curLive, prevLive, numTracked);
        }

        uint lastSp = safePoints[^1];
        for (int si = 0; si < numTracked; si++)
        {
            if (prevLive[si])
            {
                EmitLifetime(slots[si], liveStart[si], lastSp + 1, lifetimes);
            }
        }
    }

    private static void DecodeInterruptibleLifetimes(
        ref BitReader reader,
        Traits t,
        SOSCodeRange[] ranges,
        uint numSafePoints,
        List<SlotDesc> slots,
        uint numTracked,
        uint codeLength,
        List<SOSGCSlotLifetime> lifetimes)
    {
        if (numSafePoints > 0 && reader.ReadBits(1) != 0)
        {
            _ = reader.DecodeVarLengthUnsigned(PointerSizeEncBase);
        }
        reader.BitOffset += (int)(numSafePoints * numTracked);

        uint totalNormLen = 0;
        foreach (SOSCodeRange range in ranges)
        {
            totalNormLen += (range.EndOffset >> t.CodeShift) - (range.BeginOffset >> t.CodeShift);
        }

        uint numChunks = (totalNormLen + NumNormCodeOffsetsPerChunk - 1) / NumNormCodeOffsetsPerChunk;
        uint numBitsPerPointer = reader.DecodeVarLengthUnsigned(PointerSizeEncBase);
        if (numBitsPerPointer == 0)
        {
            return;
        }

        int pointerTablePos = reader.BitOffset;
        int chunksStartPos = (int)(((uint)pointerTablePos + numChunks * numBitsPerPointer + 7u) & ~7u);

        Dictionary<uint, uint> activeSlots = [];

        uint DenormInterruptibleOffset(uint normOffset)
        {
            uint remaining = normOffset;
            foreach (SOSCodeRange range in ranges)
            {
                uint startNorm = range.BeginOffset >> t.CodeShift;
                uint len = (range.EndOffset >> t.CodeShift) - startNorm;
                if (remaining < len)
                {
                    return (startNorm + remaining) << t.CodeShift;
                }
                remaining -= len;
            }
            return codeLength;
        }

        for (uint chunk = 0; chunk < numChunks; chunk++)
        {
            BitReader ptrReader = reader.At(pointerTablePos + (int)(chunk * numBitsPerPointer));
            uint chunkPointer = (uint)ptrReader.ReadBits((int)numBitsPerPointer);
            if (chunkPointer == 0)
            {
                continue;
            }

            BitReader chunkReader = reader.At(chunksStartPos + (int)(chunkPointer - 1));
            List<uint> couldBeLive = ReadCouldBeLiveSlots(ref chunkReader, numTracked);

            BitReader finalStateReader = chunkReader;
            BitReader transitionReader = chunkReader.At(chunkReader.BitOffset + couldBeLive.Count);

            uint chunkStartNorm = chunk * NumNormCodeOffsetsPerChunk;
            for (int i = 0; i < couldBeLive.Count; i++)
            {
                uint slotIndex = couldBeLive[i];
                uint finalState = (uint)finalStateReader.ReadBits(1);

                List<uint> transitions = [];
                while (transitionReader.ReadBits(1) != 0)
                {
                    transitions.Add((uint)transitionReader.ReadBits(NumNormCodeOffsetsPerChunkLog2));
                }

                uint currentState = finalState ^ (uint)(transitions.Count & 1);
                uint prevNorm = chunkStartNorm;
                foreach (uint transOffset in transitions)
                {
                    uint absNorm = chunkStartNorm + transOffset;
                    if (currentState != 0 && !activeSlots.ContainsKey(slotIndex))
                    {
                        activeSlots[slotIndex] = DenormInterruptibleOffset(prevNorm);
                    }
                    else if (currentState == 0 && activeSlots.TryGetValue(slotIndex, out uint beginOffset))
                    {
                        EmitLifetime(slots[(int)slotIndex], beginOffset, DenormInterruptibleOffset(prevNorm), lifetimes);
                        activeSlots.Remove(slotIndex);
                    }
                    currentState ^= 1;
                    prevNorm = absNorm;
                }

                if (currentState != 0 && !activeSlots.ContainsKey(slotIndex))
                {
                    activeSlots[slotIndex] = DenormInterruptibleOffset(prevNorm);
                }
                else if (currentState == 0 && activeSlots.TryGetValue(slotIndex, out uint begin))
                {
                    EmitLifetime(slots[(int)slotIndex], begin, DenormInterruptibleOffset(prevNorm), lifetimes);
                    activeSlots.Remove(slotIndex);
                }
            }
        }

        foreach ((uint slotIndex, uint beginOffset) in activeSlots)
        {
            EmitLifetime(slots[(int)slotIndex], beginOffset, codeLength, lifetimes);
        }
    }

    private static List<uint> ReadCouldBeLiveSlots(ref BitReader reader, uint numTracked)
    {
        List<uint> result = [];
        if (reader.ReadBits(1) != 0)
        {
            bool[] bits = new bool[numTracked];
            ReadRleBitVector(ref reader, numTracked, bits);
            for (uint i = 0; i < numTracked; i++)
            {
                if (bits[i])
                {
                    result.Add(i);
                }
            }
        }
        else
        {
            for (uint i = 0; i < numTracked; i++)
            {
                if (reader.ReadBits(1) != 0)
                {
                    result.Add(i);
                }
            }
        }
        return result;
    }

    private static void ReadRleBitVector(ref BitReader reader, uint numTracked, bool[] output)
    {
        bool skip = reader.ReadBits(1) == 0;
        bool report = true;
        uint pos = reader.DecodeVarLengthUnsigned(skip ? LiveStateRleSkipEncBase : LiveStateRleRunEncBase);
        skip = !skip;
        while (pos < numTracked)
        {
            uint count = reader.DecodeVarLengthUnsigned(skip ? LiveStateRleSkipEncBase : LiveStateRleRunEncBase) + 1;
            if (report)
            {
                uint end = Math.Min(pos + count, numTracked);
                for (uint i = pos; i < end; i++)
                {
                    output[i] = true;
                }
            }
            pos += count;
            skip = !skip;
            report = !report;
        }
    }

    private static void EmitLifetime(SlotDesc s, uint beginOffset, uint endOffset, List<SOSGCSlotLifetime> lifetimes) =>
        lifetimes.Add(new SOSGCSlotLifetime
        {
            BeginOffset = beginOffset,
            EndOffset = endOffset,
            IsRegister = s.IsRegister ? 1 : 0,
            RegisterNumber = s.RegisterNumber,
            SpOffset = s.SpOffset,
            BaseRegister = s.BaseRegister,
            GcFlags = s.GcFlags,
        });

    private static int CeilOfLog2(uint value) => value <= 1 ? 0 : 32 - BitOperations.LeadingZeroCount(value - 1);

    private ref struct BitReader(ReadOnlySpan<byte> data, int bitOffset = 0)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        public int BitOffset = bitOffset;

        public BitReader At(int bitOffset) => new(_data, bitOffset);

        public ulong ReadBits(int numBits)
        {
            if (numBits <= 0)
            {
                return 0;
            }

            ulong result = 0;
            int shift = 0;
            int remaining = numBits;
            while (remaining > 0)
            {
                int byteIndex = BitOffset >> 3;
                int bitInByte = BitOffset & 7;
                int take = Math.Min(remaining, 8 - bitInByte);
                uint byteVal = (uint)byteIndex < (uint)_data.Length ? _data[byteIndex] : 0u;
                ulong bits = (byteVal >> bitInByte) & ((1UL << take) - 1UL);
                result |= bits << shift;
                BitOffset += take;
                shift += take;
                remaining -= take;
            }
            return result;
        }

        public uint DecodeVarLengthUnsigned(int encBase)
        {
            uint numEncodings = 1u << encBase;
            uint result = 0;
            int shift = 0;
            while (true)
            {
                uint chunk = (uint)ReadBits(encBase + 1);
                result |= (chunk & (numEncodings - 1)) << shift;
                if ((chunk & numEncodings) == 0)
                {
                    return result;
                }
                shift += encBase;
            }
        }

        public int DecodeVarLengthSigned(int encBase)
        {
            uint numEncodings = 1u << encBase;
            uint result = 0;
            int shift = 0;
            while (true)
            {
                uint chunk = (uint)ReadBits(encBase + 1);
                result |= (chunk & (numEncodings - 1)) << shift;
                shift += encBase;
                if ((chunk & numEncodings) == 0)
                {
                    if (shift < 32 && (chunk & (numEncodings >> 1)) != 0)
                    {
                        result |= ~((1u << shift) - 1u);
                    }
                    return unchecked((int)result);
                }
            }
        }
    }
}
