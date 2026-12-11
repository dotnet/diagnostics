// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.Clrma.Interop;

/// <summary>
/// Managed COM projection for <c>ICLRManagedAnalysis</c> from <c>clrma.idl</c>.
/// </summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("8CA73A16-C017-4C8F-AD51-B758727478CA")]
public partial interface ICLRManagedAnalysis
{
    [PreserveSig]
    int GetProviderName(out string? bstrProvider);

    [PreserveSig]
    int AssociateClient(nint pUnknown);

    [PreserveSig]
    int GetThread(uint osThreadId, out ICLRMAClrThread? ppClrThread);

    [PreserveSig]
    int GetException(ulong addr, out ICLRMAClrException? ppClrException);

    [PreserveSig]
    int GetObjectInspection(out ICLRMAObjectInspection? ppObjectInspection);
}
