// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Source-generated COM interface matching <c>ILldbHostServices</c> in <c>src/SOS/lldbplugin/lldbhostservices.h</c>.
/// </summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf8)]
[Guid("27B2CB8D-BDEE-4CBD-B6EF-75880D76D46F")]
public partial interface ILldbHostServices
{
    [PreserveSig]
    int UpdateTarget(uint processId);

    [PreserveSig]
    void FlushTarget();

    [PreserveSig]
    void DestroyTarget();

    [PreserveSig]
    int DispatchCommand(
        string? commandName,
        string? arguments);

    [PreserveSig]
    void Uninitialize();
}
