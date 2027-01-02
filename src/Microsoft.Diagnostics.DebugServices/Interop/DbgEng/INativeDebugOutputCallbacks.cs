// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface]
[Guid("4bf58045-d654-4c40-b0af-683090f356dc")]
public unsafe partial interface INativeDebugOutputCallbacks
{
    [PreserveSig] int Output(DEBUG_OUTPUT mask, byte* text);
}
