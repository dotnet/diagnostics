// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("7cef8ba9-2ef7-42bf-973f-4171474f87d9")]
internal unsafe partial interface ICorDebugMetaDataLocator
{
    [PreserveSig]
    int GetMetaData(string imagePath, uint imageTimestamp, uint imageSize, uint pathBufferSize, uint* pPathBufferSize, char* pPathBuffer);
}
