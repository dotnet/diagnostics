// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("f2bce54e-4835-4f8a-836e-7981e29904d1")]
public partial interface INativeHostDataModelAccess
{
    [PreserveSig] int GetDataModel(out IntPtr manager, out IntPtr host);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("73fe19f4-a110-4500-8ed9-3c28896f508c")]
public partial interface INativeDataModelManager
{
    [PreserveSig] int Reserved03();
    [PreserveSig] int Reserved04();
    [PreserveSig] int Reserved05();
    [PreserveSig] int Reserved06();
    [PreserveSig] int Reserved07();
    [PreserveSig] int Reserved08();
    [PreserveSig] int Reserved09();
    [PreserveSig] int Reserved10();
    [PreserveSig] int Reserved11();
    [PreserveSig] int Reserved12();
    [PreserveSig] int Reserved13();
    [PreserveSig] int Reserved14();
    [PreserveSig] int Reserved15();
    [PreserveSig] int Reserved16();
    [PreserveSig] int Reserved17();
    [PreserveSig] int Reserved18();
    [PreserveSig] int GetRootNamespace(out IntPtr rootNamespace);
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeVariant
{
    public const ushort VT_BOOL = 11;

    public ushort vt;
    public ushort wReserved1;
    public ushort wReserved2;
    public ushort wReserved3;
    public IntPtr data1;
    public IntPtr data2;
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("e28c7893-3f4b-4b96-baca-293cdc55f45d")]
public unsafe partial interface INativeModelObject
{
    [PreserveSig] int Reserved03();
    [PreserveSig] int Reserved04();
    [PreserveSig] int GetIntrinsicValue(out NativeVariant intrinsicData);
    [PreserveSig] int Reserved06();
    [PreserveSig] int GetKeyValue(char* key, out IntPtr value, IntPtr* metadata);
}
