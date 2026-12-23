// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("716d14c9-119b-4ba5-af1f-0890e672416a")]
public unsafe partial interface INativeDebugAdvanced2 : INativeDebugAdvanced
{
    // Reserved methods preserve the dbgeng.h vtable layout. Do not call them.
    [PreserveSig] int Reserved05();
    [PreserveSig] int Reserved06();
    [PreserveSig] int Reserved07();
    [PreserveSig]
    int GetSymbolInformation(
        DEBUG_SYMINFO which,
        ulong arg64,
        uint arg32,
        void* buffer,
        int bufferSize,
        int* infoSize,
        void* stringBuffer,
        int stringBufferSize,
        int* stringSize);
}
