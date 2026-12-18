// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("f2df5f53-071f-47bd-9de6-5734c3fed689")]
public unsafe partial interface INativeDebugAdvanced
{
    [PreserveSig] int GetThreadContext(void* context, uint contextSize);
    [PreserveSig] int SetThreadContext(void* context, uint contextSize);
}
