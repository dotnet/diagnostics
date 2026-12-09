// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace SOS.Hosting.DbgEng.Interop
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("8c31e98c-983a-48a5-9016-6fe5d667a950")]
    public partial interface INativeDebugSymbols
    {
        [PreserveSig] int GetSymbolOptions(out SYMOPT options);
        [PreserveSig] int Reserved04();
        [PreserveSig] int Reserved05();
        [PreserveSig] int Reserved06();
        [PreserveSig] unsafe int GetNameByOffset(ulong offset, byte* buffer, uint bufferSize, out uint size, out ulong displacement);
        [PreserveSig] unsafe int GetOffsetByName(byte* name, out ulong offset);
        [PreserveSig] int Reserved09();
        [PreserveSig] unsafe int GetLineByOffset(ulong offset, out uint line, byte* buffer, uint bufferSize, out uint size, out ulong displacement);
    }
}
