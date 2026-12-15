// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("3a707211-afdd-4495-ad4f-56fecdf8163f")]
public unsafe partial interface INativeDebugSymbols2 : INativeDebugSymbols
{
    [PreserveSig] int GetModuleVersionInformation(uint index, ulong baseAddress, byte* item, byte* buffer, uint bufferSize, uint* verInfoSize);
    [PreserveSig] int Reserved53();
    [PreserveSig] int Reserved54();
    [PreserveSig] int Reserved55();
    [PreserveSig] int Reserved56();
    [PreserveSig] int Reserved57();
    [PreserveSig] int Reserved58();
    [PreserveSig] int Reserved59();
}
