// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace SOS.Hosting.DbgEng.Interop
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("6b86fe2c-2c4f-4f0c-9da2-174311acc327")]
    public partial interface INativeDebugSystemObjects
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
        [PreserveSig] unsafe int GetThreadIdsByIndex(uint start, uint count, uint* ids, uint* sysIds);
    }
}
