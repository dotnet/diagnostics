// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("88f7dfab-3ea7-4c3a-aefb-c4e8106173aa")]
public unsafe partial interface INativeDebugDataSpaces
{
    [PreserveSig] int ReadVirtual(ulong offset, byte* buffer, uint bufferSize, out int bytesRead);
    [PreserveSig] int WriteVirtual(ulong offset, byte* buffer, uint bufferSize, out int bytesWritten);
}
