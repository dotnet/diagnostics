// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.Clrma.Interop;

/// <summary>
/// Managed COM projection for <c>ICLRMAObjectInspection</c> from <c>clrma.idl</c>.
/// </summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
[Guid("836259DB-7452-4B2B-95C4-4BC52CB9ABC7")]
public partial interface ICLRMAObjectInspection
{
    [PreserveSig]
    int GetType(ulong addr, out string? pValue);

    [PreserveSig]
    int GetAddressFromCcwAddress(ulong addr, out ulong pAddress);

    [PreserveSig]
    int GetField_SystemString(ulong addr, string? bstrField, out string? pValue);

    [PreserveSig]
    int GetField_SystemUInt32(ulong addr, string? bstrField, out uint pValue);

    [PreserveSig]
    int GetField_SystemInt32(ulong addr, string? bstrField, out int pValue);
}
