// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.Clrma.Interop;

/// <summary>
/// Managed COM projection for <c>ICLRMAClrThread</c> from <c>clrma.idl</c>.
/// </summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("9849CFC9-0868-406E-9059-6B04E9ADBBB8")]
public partial interface ICLRMAClrThread
{
    [PreserveSig]
    int GetDebuggerCommand(out string? pValue);

    [PreserveSig]
    int GetOSThreadId(out uint pValue);

    [PreserveSig]
    int GetFrameCount(out uint pCount);

    [PreserveSig]
    int Frame(uint nFrame, out ulong pAddrIP, out ulong pAddrSP, out string? bstrModule, out string? bstrFunction, out ulong pDisplacement);

    [PreserveSig]
    int GetCurrentException(out ICLRMAClrException? ppClrException);

    [PreserveSig]
    int GetNestedExceptionCount(out ushort pCount);

    [PreserveSig]
    int NestedException(ushort nIndex, out ICLRMAClrException? ppClrException);
}
