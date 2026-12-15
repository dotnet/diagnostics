// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.ClrData;

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("aa8fa804-bc05-4642-b2c5-c353ed22fc63")]
internal unsafe partial interface ICLRMetadataLocator
{
    [PreserveSig]
    int GetMetadata(string imagePath, uint imageTimestamp, uint imageSize, Guid* mvid, uint mdRva, uint flags, uint bufferSize, byte* buffer, uint* dataSize);
}
