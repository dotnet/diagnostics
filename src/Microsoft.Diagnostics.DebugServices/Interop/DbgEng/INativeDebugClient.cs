// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("27fe5639-8407-4f47-8364-ee118fb08ac8")]
public unsafe partial interface INativeDebugClient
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
    [PreserveSig] int OpenDumpFile(byte* dumpFile);
    [PreserveSig] int Reserved20();
    [PreserveSig] int Reserved21();
    [PreserveSig] int Reserved22();
    [PreserveSig] int Reserved23();
    [PreserveSig] int Reserved24();
    [PreserveSig] int Reserved25();
    [PreserveSig] int Reserved26();
    [PreserveSig] int Reserved27();
    [PreserveSig] int Reserved28();
    [PreserveSig] int Reserved29();
    [PreserveSig] int CreateClient(out IntPtr client);
    [PreserveSig] int Reserved31();
    [PreserveSig] int Reserved32();
    [PreserveSig] int GetOutputCallbacks(out IntPtr callbacks);
    [PreserveSig] int SetOutputCallbacks(IntPtr callbacks);
    [PreserveSig] int Reserved35();
    [PreserveSig] int Reserved36();
    [PreserveSig] int Reserved37();
    [PreserveSig] int Reserved38();
    [PreserveSig] int GetOutputWidth(out uint columns);
    [PreserveSig] int Reserved40();
    [PreserveSig] int Reserved41();
    [PreserveSig] int Reserved42();
    [PreserveSig] int Reserved43();
    [PreserveSig] int Reserved44();
    [PreserveSig] int Reserved45();
    [PreserveSig] int SetEventCallbacks(INativeDebugEventCallbacks? callbacks);
    [PreserveSig] int FlushCallbacks();
}
