// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace SOS.Hosting.DbgEng.Interop
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("5182e668-105e-416e-ad92-24ef800424ba")]
    public partial interface INativeDebugControl
    {
        // Reserved methods preserve the dbgeng.h vtable layout. Do not call them.
        [PreserveSig] int Reserved03();
        [PreserveSig] int Reserved04();
        [PreserveSig] int Reserved05();
        [PreserveSig] int Reserved06();
        [PreserveSig] int Reserved07();
        [PreserveSig] int Reserved08();
        [PreserveSig] int Reserved09();
        [PreserveSig] int Reserved10();
        [PreserveSig] int Reserved11();
        [PreserveSig] int Reserved12();
        [PreserveSig] int Reserved13();
        [PreserveSig] int Reserved14();
        [PreserveSig] int Reserved15();
        [PreserveSig] int Reserved16();
        [PreserveSig] int Reserved17();
        [PreserveSig] int Reserved18();
        [PreserveSig] int Reserved19();
        [PreserveSig] int Reserved20();
        [PreserveSig] int Reserved21();
        [PreserveSig] int Reserved22();
        [PreserveSig] int Reserved23();
        [PreserveSig] int Reserved24();
        [PreserveSig] int Reserved25();
        [PreserveSig] int Disassemble(ulong offset, DEBUG_DISASM flags, IntPtr buffer, uint bufferSize, out uint size, out ulong endOffset);
        [PreserveSig] int Reserved27();
        [PreserveSig] int Reserved28();
        [PreserveSig] int Reserved29();
        [PreserveSig] int Reserved30();
        [PreserveSig] int Reserved31();
        [PreserveSig] int Reserved32();
        [PreserveSig] int Reserved33();
        [PreserveSig] int GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier);
        [PreserveSig] int Reserved35();
        [PreserveSig] int Reserved36();
        [PreserveSig] int Reserved37();
        [PreserveSig] int Reserved38();
        [PreserveSig] int Reserved39();
        [PreserveSig] int Reserved40();
        [PreserveSig] int GetPageSize(out uint size);
        [PreserveSig] int Reserved42();
        [PreserveSig] int Reserved43();
        [PreserveSig] int Reserved44();
        [PreserveSig] int Reserved45();
        [PreserveSig] int Reserved46();
        [PreserveSig] int Reserved47();
        [PreserveSig] int Reserved48();
        [PreserveSig] int Reserved49();
        [PreserveSig] int Reserved50();
        [PreserveSig] int Reserved51();
        [PreserveSig] int Reserved52();
        [PreserveSig] int Reserved53();
        [PreserveSig] int Reserved54();
        [PreserveSig] int Reserved55();
        [PreserveSig] int Reserved56();
        [PreserveSig] int Reserved57();
        [PreserveSig] int Reserved58();
        [PreserveSig] int Reserved59();
        [PreserveSig] int Reserved60();
        [PreserveSig] int Reserved61();
        [PreserveSig] int Reserved62();
        [PreserveSig] int Reserved63();
        [PreserveSig] int Reserved64();
        [PreserveSig] int Reserved65();
        [PreserveSig] int Reserved66();
        [PreserveSig] int Reserved67();
        [PreserveSig] int Reserved68();
        [PreserveSig] int Reserved69();
        [PreserveSig] int Reserved70();
        [PreserveSig] int Reserved71();
        [PreserveSig] int Reserved72();
        [PreserveSig] int Reserved73();
        [PreserveSig] int Reserved74();
        [PreserveSig] int Reserved75();
        [PreserveSig] int Reserved76();
        [PreserveSig] int Reserved77();
        [PreserveSig] int Reserved78();
        [PreserveSig] int Reserved79();
        [PreserveSig] int Reserved80();
        [PreserveSig] int Reserved81();
        [PreserveSig] int Reserved82();
        [PreserveSig] int Reserved83();
        [PreserveSig] int Reserved84();
        [PreserveSig] int Reserved85();
        [PreserveSig] int Reserved86();
        [PreserveSig] int Reserved87();
        [PreserveSig] int Reserved88();
        [PreserveSig] int Reserved89();
        [PreserveSig] int Reserved90();
        [PreserveSig] int Reserved91();
        [PreserveSig] int Reserved92();
        [PreserveSig] int Reserved93();
        [PreserveSig] int Reserved94();
    }
}
