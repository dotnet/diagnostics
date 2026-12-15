// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

[GeneratedComInterface]
[Guid("FE06DC28-49FB-4636-A4A3-E80DB4AE116C")]
internal unsafe partial interface ICorDebugDataTarget
{
    [PreserveSig]
    int GetPlatform(int* pTargetPlatform);

    [PreserveSig]
    int ReadVirtual(ulong address, byte* pBuffer, uint bytesRequested, uint* pBytesRead);

    [PreserveSig]
    int GetThreadContext(uint threadId, uint contextFlags, uint contextSize, byte* pContext);
}
