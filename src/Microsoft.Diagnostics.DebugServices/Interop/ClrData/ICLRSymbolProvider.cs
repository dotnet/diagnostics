// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.ClrData;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("c4f8b7e2-9d3a-4f6c-b1e5-8a2d7c3f9b1e")]
internal unsafe partial interface ICLRSymbolProvider
{
    [PreserveSig]
    int TryGetSymbolName(ulong address, uint cchName, char* pName, uint* pcchNameActual, ulong* pDisplacement);

    [PreserveSig]
    int TryGetSymbolAddress(ulong moduleBase, string name, ulong* pAddress);

    [PreserveSig]
    int TryGetFieldOffset(ulong moduleBase, string typeName, string fieldName, uint* pOffset);
}
