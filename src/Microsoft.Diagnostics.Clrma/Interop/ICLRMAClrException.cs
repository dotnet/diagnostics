// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.Clrma.Interop;

/// <summary>
/// Managed COM projection for <c>ICLRMAClrException</c> from <c>clrma.idl</c>.
/// </summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("7C165652-D539-472E-A6CF-F657FFF31751")]
public partial interface ICLRMAClrException
{
    [PreserveSig]
    int GetDebuggerCommand(out string? pValue);

    [PreserveSig]
    int GetAddress(out ulong pValue);

    [PreserveSig]
    int GetHResult(out int pValue);

    [PreserveSig]
    int GetType(out string? pValue);

    [PreserveSig]
    int GetMessage(out string? pValue);

    [PreserveSig]
    int GetFrameCount(out uint pCount);

    [PreserveSig]
    int Frame(uint nFrame, out ulong pAddrIP, out ulong pAddrSP, out string? pModule, out string? pFunction, out ulong pDisplacement);

    [PreserveSig]
    int GetInnerExceptionCount(out ushort pCount);

    [PreserveSig]
    int InnerException(ushort nIndex, out ICLRMAClrException? ppClrException);
}
