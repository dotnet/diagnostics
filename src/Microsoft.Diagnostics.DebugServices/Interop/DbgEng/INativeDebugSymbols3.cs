// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("f02fbecc-50ac-4f36-9ad9-c975e8f32ff8")]
    public unsafe partial interface INativeDebugSymbols3 : INativeDebugSymbols2
    {
        [PreserveSig] int GetNameByOffsetWide(ulong offset, char* nameBuffer, uint nameBufferSize, uint* nameSize, ulong* displacement);
        // Reserved methods preserve the dbgeng.h vtable layout. Do not call them.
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
        [PreserveSig] unsafe int GetModuleNameStringWide(DEBUG_MODNAME which, uint index, ulong baseAddress, char* buffer, uint bufferSize, uint* nameSize);
    }
}
