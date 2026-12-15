// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.ClrData;

/// <summary>
/// Shared virtual-unwind data target interface (ICLRDataTarget4 / ICorDebugDataTarget4).
/// </summary>
[GeneratedComInterface]
[Guid("E799DC06-E099-4713-BDD9-906D3CC02CF2")]
internal unsafe partial interface ICLRDataTarget4
{
    [PreserveSig]
    int VirtualUnwind(uint threadId, uint contextSize, byte* context);
}
