// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("6b86fe2c-2c4f-4f0c-9da2-174311acc327")]
    public partial interface INativeDebugSystemObjects
    {
        // Reserved methods preserve the dbgeng.h vtable layout. Do not call them.
        [PreserveSig] int Reserved03();
        [PreserveSig] int Reserved04();
        [PreserveSig] int GetCurrentThreadId(out uint id);
        [PreserveSig] int SetCurrentThreadId(uint id);
        [PreserveSig] int Reserved07();
        [PreserveSig] int Reserved08();
        [PreserveSig] int GetNumberThreads(out uint number);
        [PreserveSig] int Reserved10();
        [PreserveSig] unsafe int GetThreadIdsByIndex(uint start, uint count, uint* ids, uint* sysIds);
        [PreserveSig] int Reserved12();
        [PreserveSig] int Reserved13();
        [PreserveSig] int Reserved14();
        [PreserveSig] int GetCurrentThreadTeb(out ulong offset);
        [PreserveSig] int Reserved16();
        [PreserveSig] int GetCurrentThreadSystemId(out uint sysId);
        [PreserveSig] int GetThreadIdBySystemId(uint sysId, out uint id);
        [PreserveSig] int Reserved19();
        [PreserveSig] int Reserved20();
        [PreserveSig] int Reserved21();
        [PreserveSig] int Reserved22();
        [PreserveSig] int Reserved23();
        [PreserveSig] int Reserved24();
        [PreserveSig] int Reserved25();
        [PreserveSig] int Reserved26();
        [PreserveSig] int GetCurrentProcessSystemId(out uint sysId);
        [PreserveSig] int Reserved28();
        [PreserveSig] int GetCurrentProcessHandle(out ulong handle);
    }
}
