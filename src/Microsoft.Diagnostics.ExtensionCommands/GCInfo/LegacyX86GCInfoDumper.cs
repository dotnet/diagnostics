// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers.Binary;
using System.Text;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

/// <summary>
/// Legacy x86 InfoHdr + pointer table GCInfo dumper matching <c>src\shared\gcdump\i386\gcdumpx86.cpp</c>.
/// </summary>
internal static class LegacyX86GCInfoDumper
{
    private const uint HasSpecial = 0xFFFFFFFF;
    private const uint InvalidRevPInvokeOffset = 0xFFFFFFFF;
    private const uint HasRevPInvokeOffset = 0xFFFFFFFE;
    private const uint OffsetMask = 0x3;
    private const uint ByRefFlag = 0x1;
    private const uint PinnedFlag = 0x2;

    private static readonly string[] s_regNames = ["EAX", "ECX", "EDX", "EBX", "ESP", "EBP", "ESI", "EDI"];
    private static readonly string[] s_calleeSavedRegNames = ["EDI", "ESI", "EBX", "EBP"];
    private static readonly uint[] s_callCommonDelta = [6, 8, 10, 12];

    private static ReadOnlySpan<uint> CallPatternTable =>
    [
        0x0a000200, 0x0c000200, 0x0c000201, 0x0a000300, 0x0c000300, 0x0e000200, 0x10000200, 0x0b000200,
        0x0d000200, 0x08000200, 0x0c000301, 0x11000200, 0x0e000300, 0x12000200, 0x10000300, 0x11000300,
        0x0a000201, 0x0a000100, 0x0f000200, 0x13000200, 0x08000300, 0x15000200, 0x0d000201, 0x0c000100,
        0x0d000300, 0x23000200, 0x1b000200, 0x14000200, 0x0f000300, 0x0a000700, 0x09000200, 0x12000300,
        0x16000200, 0x07000200, 0x09000300, 0x0c000700, 0x0c000600, 0x0e000100, 0x1a000200, 0x18000200,
        0x17000200, 0x1f000200, 0x13000300, 0x0a000600, 0x0e000600, 0x08000201, 0x0b000300, 0x0a000301,
        0x07000100, 0x13000100, 0x09000301, 0x19000200, 0x11000700, 0x21000200, 0x0d000202, 0x10000100,
        0x0f000600, 0x14000300, 0x0c000500, 0x08000301, 0x20000200, 0x10000700, 0x0f000100, 0x1e000200,
        0x0c000400, 0x16000300, 0x12000600, 0x22000200, 0x1d000200, 0x0c000f00, 0x0e000700, 0x0a000400,
        0x09000201, 0x10000600, 0x15000300, 0x0a000101, 0x0a000b00, 0x0c000601, 0x09000700, 0x07000300,
    ];

    private struct InfoHdr
    {
        public byte PrologSize;
        public byte EpilogSize;
        public byte EpilogCount;
        public bool EpilogAtEnd;
        public bool EdiSaved;
        public bool EsiSaved;
        public bool EbxSaved;
        public bool EbpSaved;
        public bool EbpFrame;
        public bool Interruptible;
        public bool DoubleAlign;
        public bool Security;
        public bool Handlers;
        public bool LocalAlloc;
        public bool EditAndContinue;
        public bool VarArgs;
        public bool ProfCallbacks;
        public bool GenericsContext;
        public bool GenericsContextIsMethodDesc;
        public byte ReturnKind;
        public ushort ArgCount;
        public uint FrameSize;
        public uint UntrackedCount;
        public uint VarPtrTableSize;
        public uint GsCookieOffset;
        public uint SyncStartOffset;
        public uint SyncEndOffset;
        public uint RevPInvokeOffset;
        public uint NoGCRegionCount;

        public InfoHdr(
            byte prologSize, byte epilogSize, byte epilogCount, byte epilogAtEnd,
            byte ediSaved, byte esiSaved, byte ebxSaved, byte ebpSaved,
            byte ebpFrame, byte interruptible, byte doubleAlign, byte security,
            byte handlers, byte localAlloc, byte editAndContinue, byte varArgs,
            byte profCallbacks, byte genericsContext, byte genericsContextIsMethodDesc, byte returnKind,
            ushort argCount, uint frameSize, uint untrackedCount, uint varPtrTableSize)
        {
            PrologSize = prologSize;
            EpilogSize = epilogSize;
            EpilogCount = epilogCount;
            EpilogAtEnd = epilogAtEnd != 0;
            EdiSaved = ediSaved != 0;
            EsiSaved = esiSaved != 0;
            EbxSaved = ebxSaved != 0;
            EbpSaved = ebpSaved != 0;
            EbpFrame = ebpFrame != 0;
            Interruptible = interruptible != 0;
            DoubleAlign = doubleAlign != 0;
            Security = security != 0;
            Handlers = handlers != 0;
            LocalAlloc = localAlloc != 0;
            EditAndContinue = editAndContinue != 0;
            VarArgs = varArgs != 0;
            ProfCallbacks = profCallbacks != 0;
            GenericsContext = genericsContext != 0;
            GenericsContextIsMethodDesc = genericsContextIsMethodDesc != 0;
            ReturnKind = returnKind;
            ArgCount = argCount;
            FrameSize = frameSize;
            UntrackedCount = untrackedCount;
            VarPtrTableSize = varPtrTableSize;
            GsCookieOffset = 0;
            SyncStartOffset = 0;
            SyncEndOffset = 0;
            RevPInvokeOffset = InvalidRevPInvokeOffset;
            NoGCRegionCount = 0;
        }
    }

    private const uint Y = HasSpecial;

    private static readonly InfoHdr[] s_infoHdrTable =
    [
        new(  0,  1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  0,  1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  0,  1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  0,  1, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  1,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  1,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  2,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3,  0,  0,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4,  0,  0,  0),
        new(  0,  3, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4,  0,  1,  0),
        new(  1,  0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  1,  0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  1,  0,  Y),
        new(  1,  2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  1,  2, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  1,  2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  1,  2, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  1,  2, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  1,  2, 2, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  1,  2, 3, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  1,  4, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  1,  4, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  1,  0),
        new(  1,  4, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  1,  4, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  2,  0),
        new(  1,  4, 2, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  2,  3, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  2,  3, 1, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  3, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  3, 1, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  3, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  2,  3, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  2,  3, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  3, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  3, 2, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  3, 3, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  2,  5, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  2,  5, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  2,  5, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  2,  5, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  1,  0),
        new(  2,  5, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  2,  5, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  1,  0),
        new(  2,  5, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  2,  0),
        new(  2,  6, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  2,  7, 1, 0, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  Y),
        new(  2,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  3,  4, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  3,  4, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  3,  4, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  3,  4, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  3,  4, 2, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  3,  4, 2, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  3,  6, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  3,  6, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  3,  6, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  3,  6, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  1,  0),
        new(  3,  6, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  3,  6, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  2,  0),
        new(  3,  6, 2, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  3,  8, 1, 0, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  9,  2,  Y),
        new(  4,  5, 1, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  4,  5, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  4,  5, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  4,  5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  4,  5, 2, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  4,  7, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  4,  7, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  4,  7, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new(  4,  7, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  1,  0),
        new(  4,  7, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  0,  0,  0),
        new(  5,  4, 1, 1, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  5,  6, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  5,  6, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  0),
        new(  5,  6, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  4,  0,  0),
        new(  5,  6, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  5,  6, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new(  5,  6, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  1,  0,  Y),
        new(  5,  6, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  1,  0,  0),
        new(  5,  8, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  1,  0,  0),
        new(  6,  0, 0, 0, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  6,  0, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  6,  4, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  Y),
        new(  6,  4, 1, 1, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  Y),
        new(  6,  6, 1, 0, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  6,  6, 1, 1, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new(  6,  7, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  0),
        new(  7,  4, 1, 0, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  0),
        new(  7,  5, 1, 0, 0, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  3,  0,  Y),
        new(  7,  5, 1, 0, 0, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  5,  0,  Y),
        new(  7,  8, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  3,  0,  Y),
        new(  7,  8, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  0),
        new(  7,  8, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  Y),
        new(  7,  8, 2, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  3,  0,  Y),
        new(  7, 10, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  6,  1,  Y),
        new(  7, 10, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  2,  0,  0),
        new(  7, 10, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  2,  1,  Y),
        new(  7, 10, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  2,  0,  0),
        new(  7, 10, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  3,  0,  Y),
        new(  8,  3, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  1,  0),
        new(  8,  6, 1, 1, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  0),
        new(  9,  4, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  1,  0),
        new(  9,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  0,  0),
        new(  9,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  Y),
        new( 10,  5, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  4,  1,  0),
        new( 10,  5, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  1,  0),
        new( 11,  6, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  4,  1,  0),
        new( 12,  5, 1, 1, 0, 1, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  0),
        new( 13,  8, 1, 0, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  9,  0,  Y),
        new( 13,  8, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  2,  1,  0),
        new( 13, 10, 1, 0, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2,  6,  1,  Y),
        new( 14,  7, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new( 16,  7, 1, 0, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  4,  0,  Y),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  0,  0,  Y),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  3,  0,  0),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  4,  0,  0),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  4,  0,  Y),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  5,  0,  Y),
        new( 16,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  6,  0,  Y),
        new( 16,  7, 2, 0, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  4,  0,  Y),
        new( 16,  9, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1,  4,  1,  Y),
        new( 16,  9, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 2,  4,  1,  Y),
        new( 19,  7, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  5,  0,  Y),
        new( 24,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,  5,  0,  Y),
        new( 45,  9, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,  0,  0,  0),
        new( 51,  7, 1, 0, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 13,  0,  Y),
        new( 51,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,  1,  0,  Y),
        new( 51,  7, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 11,  0,  0),
    ];

    public static void Dump(IConsoleService console, ReadOnlySpan<byte> table, uint gcVersion)
    {
        int pos = 0;
        console.WriteLine("Method info block:");
        uint methodSize = DecodeUnsigned(table, ref pos);
        InfoHdr header = DecodeHeader(table, ref pos, gcVersion);

        bool hasArgTabOffset = false;
        if (header.UntrackedCount == HasSpecial)
        {
            hasArgTabOffset = true;
            header.UntrackedCount = DecodeUnsigned(table, ref pos);
        }
        if (header.VarPtrTableSize == HasSpecial)
        {
            hasArgTabOffset = true;
            header.VarPtrTableSize = DecodeUnsigned(table, ref pos);
        }
        if (header.GsCookieOffset == HasSpecial)
        {
            header.GsCookieOffset = DecodeUnsigned(table, ref pos);
        }
        if (header.SyncStartOffset == HasSpecial)
        {
            header.SyncStartOffset = DecodeUnsigned(table, ref pos);
            header.SyncEndOffset = DecodeUnsigned(table, ref pos);
        }
        if (header.RevPInvokeOffset == HasRevPInvokeOffset)
        {
            header.RevPInvokeOffset = DecodeUnsigned(table, ref pos);
        }
        if (header.NoGCRegionCount == HasSpecial)
        {
            hasArgTabOffset = true;
            header.NoGCRegionCount = DecodeUnsigned(table, ref pos);
        }
        else if (header.NoGCRegionCount > 0)
        {
            hasArgTabOffset = true;
        }

        console.WriteLine($"    method      size   = {methodSize:X4}");
        console.WriteLine($"    prolog      size   = {header.PrologSize,2} ");
        console.WriteLine($"    epilog      size   = {header.EpilogSize,2} ");
        console.WriteLine($"    epilog     count   = {header.EpilogCount,2} ");
        console.WriteLine($"    epilog      end    = {(header.EpilogAtEnd ? "yes" : "no")}  ");

        StringBuilder saved = new("    callee-saved regs  = ");
        if (header.EdiSaved) { saved.Append("EDI "); }
        if (header.EsiSaved) { saved.Append("ESI "); }
        if (header.EbxSaved) { saved.Append("EBX "); }
        if (header.EbpSaved) { saved.Append("EBP "); }
        console.WriteLine(saved.ToString());

        console.WriteLine($"    ebp frame          = {(header.EbpFrame ? "yes" : "no")}  ");
        console.WriteLine($"    fully interruptible= {(header.Interruptible ? "yes" : "no")}  ");
        console.WriteLine($"    double align       = {(header.DoubleAlign ? "yes" : "no")}  ");
        console.WriteLine($"    arguments size     = {header.ArgCount,2} DWORDs");
        console.WriteLine($"    stack frame size   = {header.FrameSize,2} DWORDs");
        console.WriteLine($"    untracked count    = {header.UntrackedCount,2} ");
        console.WriteLine($"    var ptr tab count  = {header.VarPtrTableSize,2} ");

        if (header.Security) { console.WriteLine("    security check obj = yes"); }
        if (header.Handlers) { console.WriteLine("    exception handlers = yes"); }
        if (header.LocalAlloc) { console.WriteLine("    localloc           = yes"); }
        if (header.EditAndContinue) { console.WriteLine("    edit & continue    = yes"); }
        if (header.ProfCallbacks) { console.WriteLine("    profiler callbacks = yes"); }
        if (header.VarArgs) { console.WriteLine("    varargs            = yes"); }
        if (header.GsCookieOffset != 0)
        {
            console.WriteLine($"    GuardStack cookie  = [{(header.EbpFrame ? "EBP-" : "ESP+")}{header.GsCookieOffset}]");
        }
        if (header.SyncStartOffset != 0)
        {
            console.WriteLine($"    Sync region = [{header.SyncStartOffset},{header.SyncEndOffset}] ([0x{header.SyncStartOffset:x},0x{header.SyncEndOffset:x}])");
        }
        if (header.NoGCRegionCount > 0)
        {
            console.WriteLine($"    no GC region count = {header.NoGCRegionCount,2} ");
        }

        if (header.EpilogCount > 1 || (header.EpilogCount != 0 && !header.EpilogAtEnd))
        {
            uint offs = 0;
            for (uint i = 0; i < header.EpilogCount; i++)
            {
                offs += DecodeUnsigned(table, ref pos);
                console.WriteLine($"    epilog #{i,2}    at   {offs:X4}");
            }
        }
        else if (header.EpilogCount != 0)
        {
            console.WriteLine($"    epilog        at   {methodSize - header.EpilogSize:X4}");
        }

        if (hasArgTabOffset)
        {
            uint argTabOffset = DecodeUnsigned(table, ref pos);
            console.WriteLine($"    argTabOffset = {argTabOffset:x}  ");
        }

        console.WriteLine();
        console.WriteLine("Pointer table:");
        DumpGCTable(console, table, ref pos, header);
    }

    private static InfoHdr DecodeHeader(ReadOnlySpan<byte> table, ref int pos, uint gcVersion)
    {
        int setRetKindMax = gcVersion >= 5 ? 7 : 3;
        int setNoGcRegionsCnt = setRetKindMax + 1;
        int ffffNoGcRegionCnt = setNoGcRegionsCnt + 5;

        byte nextByte = table[pos++];
        byte encoding = (byte)(nextByte & 0x7Fu);
        InfoHdr hdr = s_infoHdrTable[encoding];

        while ((nextByte & 0x80) != 0)
        {
            nextByte = table[pos++];
            encoding = (byte)(nextByte & 0x7Fu);

            if (encoding < 0x50)
            {
                if (encoding < 0x08) { hdr.FrameSize = encoding; }
                else if (encoding < 0x11) { hdr.ArgCount = (ushort)(encoding - 0x08); }
                else if (encoding < 0x22) { hdr.PrologSize = (byte)(encoding - 0x11); }
                else if (encoding < 0x2D) { hdr.EpilogSize = (byte)(encoding - 0x22); }
                else if (encoding < 0x37)
                {
                    hdr.EpilogCount = (byte)((encoding - 0x2D) / 2);
                    hdr.EpilogAtEnd = ((encoding - 0x2D) & 1) != 0;
                }
                else if (encoding < 0x3B) { hdr.UntrackedCount = (uint)(encoding - 0x37); }
                else
                {
                    switch (encoding)
                    {
                        case 0x3B: hdr.EdiSaved = !hdr.EdiSaved; break;
                        case 0x3C: hdr.EsiSaved = !hdr.EsiSaved; break;
                        case 0x3D: hdr.EbxSaved = !hdr.EbxSaved; break;
                        case 0x3E: hdr.EbpSaved = !hdr.EbpSaved; break;
                        case 0x3F: hdr.EbpFrame = !hdr.EbpFrame; break;
                        case 0x40: hdr.Interruptible = !hdr.Interruptible; break;
                        case 0x41: hdr.DoubleAlign = !hdr.DoubleAlign; break;
                        case 0x42: hdr.Security = !hdr.Security; break;
                        case 0x43: hdr.Handlers = !hdr.Handlers; break;
                        case 0x44: hdr.LocalAlloc = !hdr.LocalAlloc; break;
                        case 0x45: hdr.EditAndContinue = !hdr.EditAndContinue; break;
                        case 0x46: hdr.VarPtrTableSize ^= HasSpecial; break;
                        case 0x47: hdr.UntrackedCount = HasSpecial; break;
                        case 0x48: hdr.VarArgs = !hdr.VarArgs; break;
                        case 0x49: hdr.ProfCallbacks = !hdr.ProfCallbacks; break;
                        case 0x4A: hdr.GsCookieOffset ^= HasSpecial; break;
                        case 0x4B: hdr.SyncStartOffset ^= HasSpecial; break;
                        case 0x4C: hdr.GenericsContext = !hdr.GenericsContext; break;
                        case 0x4D: hdr.GenericsContextIsMethodDesc = !hdr.GenericsContextIsMethodDesc; break;
                        case 0x4E: hdr.RevPInvokeOffset ^= InvalidRevPInvokeOffset ^ HasRevPInvokeOffset; break;
                        case 0x4F:
                            nextByte = table[pos++];
                            encoding = (byte)(nextByte & 0x7Fu);
                            if (encoding <= setRetKindMax)
                            {
                                hdr.ReturnKind = (byte)(encoding & 3);
                            }
                            else if (encoding < ffffNoGcRegionCnt)
                            {
                                hdr.NoGCRegionCount = (uint)(encoding - setNoGcRegionsCnt);
                            }
                            else if (encoding == ffffNoGcRegionCnt)
                            {
                                hdr.NoGCRegionCount = HasSpecial;
                            }
                            break;
                    }
                }
            }
            else
            {
                switch (encoding >> 4)
                {
                    case 5:
                        hdr.FrameSize = (hdr.FrameSize << 4) + (uint)(encoding & 0xF);
                        break;
                    case 6:
                        hdr.ArgCount = (ushort)((hdr.ArgCount << 4) + (encoding & 0xF));
                        break;
                    case 7:
                        if ((encoding & 0x8) == 0)
                        {
                            hdr.PrologSize = (byte)((hdr.PrologSize << 3) + (encoding & 0x7));
                        }
                        else
                        {
                            hdr.EpilogSize = (byte)((hdr.EpilogSize << 3) + (encoding & 0x7));
                        }
                        break;
                }
            }
        }

        return hdr;
    }

    private static void DumpGCTable(IConsoleService console, ReadOnlySpan<byte> table, ref int pos, in InfoHdr header)
    {
        uint calleeSavedRegs = 0;
        if (header.DoubleAlign)
        {
            if (header.EdiSaved) { calleeSavedRegs++; }
            if (header.EsiSaved) { calleeSavedRegs++; }
            if (header.EbxSaved) { calleeSavedRegs++; }
        }

        for (uint i = 0; i < header.NoGCRegionCount; i++)
        {
            uint regionOffset = DecodeUnsigned(table, ref pos);
            uint regionSize = DecodeUnsigned(table, ref pos);
            console.WriteLine($"[{regionOffset:X4}-{regionOffset + regionSize:X4}) no GC region");
        }

        int lastStkOffs = 0;
        for (uint i = 0; i < header.UntrackedCount; i++)
        {
            char reg = header.EbpFrame ? 'B' : 'S';
            int delta = DecodeSigned(table, ref pos);
            int stkOffs = lastStkOffs - delta;
            lastStkOffs = stkOffs;

            uint lowBits = unchecked((uint)stkOffs) & OffsetMask;
            stkOffs &= ~(int)OffsetMask;

            if (header.DoubleAlign && unchecked((uint)stkOffs) >= 4u * (header.FrameSize + calleeSavedRegs))
            {
                reg = 'B';
                stkOffs -= (int)(4u * (header.FrameSize + calleeSavedRegs));
            }

            string slot = stkOffs < 0 ? $"[E{reg}P-{-stkOffs:X2}H]" : $"[E{reg}P+{stkOffs:X2}H]";
            console.WriteLine($"            {slot} an untracked {((lowBits & PinnedFlag) != 0 ? "pinned " : "")}{((lowBits & ByRefFlag) != 0 ? "byref" : "")} local");
        }

        uint curOffs = 0;
        for (uint i = 0; i < header.VarPtrTableSize; i++)
        {
            uint varOffs = DecodeUnsigned(table, ref pos);
            uint begOffs = curOffs + DecodeUnsigned(table, ref pos);
            uint endOffs = begOffs + DecodeUnsigned(table, ref pos);
            curOffs = begOffs;

            uint lowBits = varOffs & OffsetMask;
            varOffs &= ~OffsetMask;
            console.WriteLine($"{begOffs:X4}..{endOffs:X4}  [E{(header.EbpFrame ? "BP-" : "SP+")}{varOffs:X2}H] a {((lowBits & ByRefFlag) != 0 ? "byref " : "")}{((lowBits & PinnedFlag) != 0 ? "pinned" : "")} pointer");
        }

        curOffs = 0;
        if (header.Interruptible)
        {
            DumpInterruptibleTable(console, table, ref pos, in header, ref curOffs);
        }
        else if (header.EbpFrame)
        {
            DumpEbpPartiallyInterruptibleTable(console, table, ref pos, in header, ref curOffs);
        }
        else
        {
            DumpEspPartiallyInterruptibleTable(console, table, ref pos, ref curOffs);
        }
    }

    private static void DumpInterruptibleTable(IConsoleService console, ReadOnlySpan<byte> table, ref int pos, in InfoHdr header, ref uint curOffs)
    {
        uint argCnt = 0;
        bool isThis = false;
        bool iptr = false;

        while (pos < table.Length)
        {
            uint val = table[pos++];
            if ((val & 0x80) == 0)
            {
                curOffs += val & 0x7;
                console.WriteLine($"{curOffs:X4}        reg {s_regNames[(val >> 3) & 7]} becoming {((val & 0x40) != 0 ? "live" : "dead")}{(isThis ? " 'this'" : "")}{(iptr ? " (iptr)" : "")}");
                isThis = false;
                iptr = false;
                continue;
            }

            uint argOffs = (val & 0x38) >> 3;
            if (argOffs < 6)
            {
                curOffs += val & 0x07;
                WriteInterruptibleArg(console, in header, curOffs, isPop: (val & 0x40) != 0, argOffs, ref argCnt, ref isThis, ref iptr);
                continue;
            }

            if (argOffs == 6)
            {
                if ((val & 0x40) != 0)
                {
                    curOffs += ((val & 0x07) + 1) << 3;
                }
                else
                {
                    curOffs += val & 0x07;
                    argCnt++;
                    console.WriteLine($"{curOffs:X4}        push non-ptr ({argCnt})");
                }
                continue;
            }

            switch (val)
            {
                case 0xFF:
                    return;
                case 0xBC:
                    isThis = true;
                    break;
                case 0xBF:
                    iptr = true;
                    break;
                case 0xB8:
                    curOffs += DecodeUnsigned(table, ref pos);
                    break;
                case 0xF8:
                case 0xFC:
                    argOffs = DecodeUnsigned(table, ref pos);
                    WriteInterruptibleArg(console, in header, curOffs, isPop: (val & 0x04) != 0, argOffs, ref argCnt, ref isThis, ref iptr);
                    break;
                case 0xFD:
                    argOffs = DecodeUnsigned(table, ref pos);
                    console.WriteLine($"{curOffs:X4}        kill args {argOffs,2}");
                    break;
                case 0xF9:
                    argCnt += DecodeUnsigned(table, ref pos);
                    break;
                default:
                    console.WriteLine($"Unexpected special code {val:X4}");
                    return;
            }
        }
    }

    private static void WriteInterruptibleArg(
        IConsoleService console,
        in InfoHdr header,
        uint curOffs,
        bool isPop,
        uint argOffs,
        ref uint argCnt,
        ref bool isThis,
        ref bool iptr)
    {
        if (isPop)
        {
            if (argOffs != 0)
            {
                if (!header.EbpFrame)
                {
                    argCnt -= argOffs;
                    console.WriteLine($"{curOffs:X4}        pop {argOffs,2} args ({argCnt})");
                }
                else
                {
                    console.WriteLine($"{curOffs:X4}        pop {argOffs,2} ptrs");
                }
            }
        }
        else
        {
            StringBuilder line = new($"{curOffs:X4}        push ptr {argOffs,2}");
            if (!header.EbpFrame)
            {
                argCnt = argOffs + 1;
                line.Append($"  ({argCnt})");
            }
            if (isThis) { line.Append(" 'this'"); }
            if (iptr) { line.Append(" (iptr)"); }
            console.WriteLine(line.ToString());
            isThis = false;
            iptr = false;
        }
    }

    private static void DumpEbpPartiallyInterruptibleTable(IConsoleService console, ReadOnlySpan<byte> table, ref int pos, in InfoHdr header, ref uint curOffs)
    {
        while (pos < table.Length)
        {
            uint argMask = 0;
            uint byrefArgMask = 0;
            uint regMask;
            uint byrefRegMask = 0;
            uint argCnt = 0;
            int argTabPos = 0;

            uint encType = table[pos++];
            switch (encType)
            {
                case 0xFF:
                    return;

                case 0xFD:
                    argMask = table[pos++];
                    uint v = table[pos++];
                    argMask |= (v & 0xF0) << 4;
                    uint nxt = table[pos++];
                    curOffs += (v & 0x0F) + ((nxt & 0x1F) << 4);
                    regMask = nxt >> 5;
                    break;

                case 0xF9:
                    curOffs += table[pos++];
                    v = table[pos++];
                    argMask = v & 0x1F;
                    regMask = v >> 5;
                    v = table[pos++];
                    byrefArgMask = v & 0x1F;
                    byrefRegMask = v >> 5;
                    break;

                case 0xFE:
                case 0xFA:
                    v = table[pos++];
                    regMask = v & 0x7;
                    byrefRegMask = v >> 4;
                    curOffs += ReadUInt32(table, ref pos);
                    argMask = ReadUInt32(table, ref pos);
                    if (encType == 0xFA)
                    {
                        byrefArgMask = ReadUInt32(table, ref pos);
                    }
                    break;

                case 0xFB:
                    v = table[pos++];
                    regMask = v & 0x7;
                    byrefRegMask = v >> 4;
                    curOffs = ReadUInt32(table, ref pos);
                    argCnt = ReadUInt32(table, ref pos);
                    uint argTabSize = ReadUInt32(table, ref pos);
                    argTabPos = pos;
                    pos += (int)argTabSize;
                    break;

                default:
                    if ((encType & 0x80) == 0)
                    {
                        if ((encType & 0x0F) != 0)
                        {
                            curOffs += encType & 0x0F;
                            regMask = (encType & 0x70) >> 4;
                        }
                        else
                        {
                            string reg = (encType & 0x10) != 0 ? "EDI" : (encType & 0x20) != 0 ? "ESI" : "EBX";
                            console.WriteLine($"            thisptr in {reg}");
                            continue;
                        }
                    }
                    else
                    {
                        curOffs += encType & 0x7F;
                        v = table[pos++];
                        regMask = v >> 5;
                        argMask = v & 0x1F;
                    }
                    break;
            }

            StringBuilder line = new($"{curOffs:X4}        call [ ");
            if ((regMask & 1) != 0) { line.Append("EDI").Append((byrefRegMask & 1) != 0 ? '\'' : ' '); }
            if ((regMask & 2) != 0) { line.Append("ESI").Append((byrefRegMask & 2) != 0 ? '\'' : ' '); }
            if ((regMask & 4) != 0) { line.Append("EBX").Append((byrefRegMask & 4) != 0 ? '\'' : ' '); }
            if (!header.EbpFrame && (regMask & 8) != 0) { line.Append("EBP "); }

            if (argCnt != 0)
            {
                line.Append("] ptrArgs=[");
                int p = argTabPos;
                for (uint i = 0; i < argCnt; i++)
                {
                    uint argVal = DecodeUnsigned(table, ref p);
                    uint stkOffs = argVal & ~ByRefFlag;
                    if (i > 0) { line.Append(' '); }
                    line.Append($"{stkOffs}{((argVal & ByRefFlag) != 0 ? "i" : "")}");
                }
                line.Append(']');
            }
            else
            {
                line.Append($"] argMask={argMask:X2}");
                if (byrefArgMask != 0) { line.Append($" (iargs={byrefArgMask:X2})"); }
            }

            console.WriteLine(line.ToString());
        }
    }

    private static void DumpEspPartiallyInterruptibleTable(IConsoleService console, ReadOnlySpan<byte> table, ref int pos, ref uint curOffs)
    {
        uint imask = 0;

        while (pos < table.Length)
        {
            uint val = table[pos++];
            if ((val & 0x80) == 0)
            {
                if ((val & 0x40) == 0)
                {
                    if ((val & 0x20) == 0)
                    {
                        curOffs += val & 0x1F;
                        console.WriteLine($"{curOffs:X4}        push");
                    }
                    else
                    {
                        uint pushCount = DecodeUnsigned(table, ref pos);
                        console.WriteLine($"{curOffs:X4}       push {pushCount}");
                    }
                }
                else
                {
                    if ((val & 0x3F) == 0)
                    {
                        curOffs += DecodeUnsigned(table, ref pos);
                    }
                    else
                    {
                        uint popSize = (val & 0x30) >> 4;
                        curOffs += val & 0x0F;
                        if (popSize > 0)
                        {
                            console.WriteLine($"{curOffs:X4}        pop {popSize}");
                        }
                    }
                }
                continue;
            }

            uint callArgCnt;
            uint callRegMask;
            uint callPndMask = 0;
            bool callPndTab = false;
            uint callPndTabCnt = 0;

            switch ((val & 0x70) >> 4)
            {
                case 5:
                    callRegMask = val & 0xF;
                    uint v = table[pos++];
                    callPndMask = v & 0x7;
                    callArgCnt = (v >> 3) & 0x7;
                    curOffs += s_callCommonDelta[v >> 6];
                    break;

                case 6:
                    callRegMask = val & 0xF;
                    callArgCnt = DecodeUnsigned(table, ref pos);
                    callPndMask = DecodeUnsigned(table, ref pos);
                    break;

                case 7:
                    switch (val & 0x0C)
                    {
                        case 0x00:
                            imask = DecodeUnsigned(table, ref pos);
                            console.WriteLine($"            iptrMask = {imask:X2}");
                            continue;
                        case 0x04:
                            console.WriteLine($"            thisptr in {s_calleeSavedRegNames[val & 0x3]}");
                            continue;
                        case 0x08:
                            v = table[pos++];
                            callRegMask = v & 0xF;
                            imask = v >> 4;
                            curOffs += ReadUInt32(table, ref pos);
                            callArgCnt = ReadUInt32(table, ref pos);
                            callPndTabCnt = ReadUInt32(table, ref pos);
                            _ = ReadUInt32(table, ref pos);
                            callPndTab = true;
                            break;
                        case 0x0C:
                            return;
                        default:
                            return;
                    }
                    break;

                default:
                    uint pat = CallPatternTable[(int)(val & 0x7F)];
                    callArgCnt = pat & 0xFF;
                    callRegMask = (pat >> 8) & 0xFF;
                    callPndMask = (pat >> 16) & 0xFF;
                    curOffs += (pat >> 24) & 0xFF;
                    break;
            }

            StringBuilder line = new($"{curOffs:X4}        call {callArgCnt} [ ");
            uint iregMask = imask & 0xF;
            uint iargMask = imask >> 4;
            if ((callRegMask & 1) != 0) { line.Append("EDI").Append((iregMask & 1) != 0 ? '\'' : ' '); }
            if ((callRegMask & 2) != 0) { line.Append("ESI").Append((iregMask & 2) != 0 ? '\'' : ' '); }
            if ((callRegMask & 4) != 0) { line.Append("EBX").Append((iregMask & 4) != 0 ? '\'' : ' '); }
            if ((callRegMask & 8) != 0) { line.Append("EBP").Append((iregMask & 8) != 0 ? '\'' : ' '); }
            line.Append(']');

            if (callPndTab)
            {
                line.Append($" argOffs({callPndTabCnt}) =");
                for (uint i = 0; i < callPndTabCnt; i++)
                {
                    uint pndOffs = DecodeUnsigned(table, ref pos);
                    line.Append($" {pndOffs:X4}");
                }
            }
            else
            {
                if (callPndMask != 0) { line.Append($" argMask={callPndMask:X2}"); }
                if (iargMask != 0) { line.Append($" (iargs={iargMask:X2})"); }
            }
            console.WriteLine(line.ToString());
            imask = 0;
        }
    }

    private static uint DecodeUnsigned(ReadOnlySpan<byte> data, ref int pos)
    {
        byte b = data[pos++];
        uint value = b & 0x7Fu;
        while ((b & 0x80) != 0)
        {
            b = data[pos++];
            value = (value << 7) + (b & 0x7Fu);
        }
        return value;
    }

    private static int DecodeSigned(ReadOnlySpan<byte> data, ref int pos)
    {
        byte first = data[pos++];
        byte b = first;
        int value = b & 0x3F;
        while ((b & 0x80) != 0)
        {
            b = data[pos++];
            value = (value << 7) + (b & 0x7F);
        }
        return (first & 0x40) != 0 ? -value : value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, ref int pos)
    {
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        return value;
    }
}
