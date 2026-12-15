// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng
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
        [PreserveSig] int Reserved11();
        [PreserveSig] int GetNumberModules(out uint loaded, out uint unloaded);
        [PreserveSig] int GetModuleByIndex(uint index, out ulong baseAddress);
        [PreserveSig] unsafe int GetModuleByModuleName(byte* name, uint startIndex, out uint index, out ulong baseAddress);
        [PreserveSig] int GetModuleByOffset(ulong offset, uint startIndex, out uint index, out ulong baseAddress);
        [PreserveSig] unsafe int GetModuleNames(
            uint index,
            ulong baseAddress,
            byte* imageNameBuffer,
            uint imageNameBufferSize,
            uint* imageNameSize,
            byte* moduleNameBuffer,
            uint moduleNameBufferSize,
            uint* moduleNameSize,
            byte* loadedImageNameBuffer,
            uint loadedImageNameBufferSize,
            uint* loadedImageNameSize);
        [PreserveSig] unsafe int GetModuleParameters(uint count, ulong* bases, uint start, DEBUG_MODULE_PARAMETERS* parameters);
        [PreserveSig] int Reserved18();
        [PreserveSig] int Reserved19();
        [PreserveSig] unsafe int GetTypeId(ulong module, byte* name, out uint typeId);
        [PreserveSig] int Reserved21();
        [PreserveSig] unsafe int GetFieldOffset(ulong module, uint typeId, byte* field, out uint offset);
        [PreserveSig] int Reserved23();
        [PreserveSig] int Reserved24();
        [PreserveSig] int Reserved25();
        [PreserveSig] int Reserved26();
        [PreserveSig] int Reserved27();
        [PreserveSig] int Reserved28();
        [PreserveSig] int Reserved29();
        [PreserveSig] int Reserved30();
        [PreserveSig] int Reserved31();
        [PreserveSig] int Reserved32();
        [PreserveSig] int Reserved33();
        [PreserveSig] int Reserved34();
        [PreserveSig] int Reserved35();
        [PreserveSig] int Reserved36();
        [PreserveSig] int Reserved37();
        [PreserveSig] int Reserved38();
        [PreserveSig] unsafe int Reload(byte* module);
        [PreserveSig] unsafe int GetSymbolPath(byte* buffer, uint bufferSize, out uint pathSize);
        [PreserveSig] unsafe int SetSymbolPath(byte* path);
        [PreserveSig] int Reserved42();
        [PreserveSig] int Reserved43();
        [PreserveSig] int Reserved44();
        [PreserveSig] int Reserved45();
        [PreserveSig] int Reserved46();
        [PreserveSig] int Reserved47();
        [PreserveSig] int Reserved48();
        [PreserveSig] int Reserved49();
        [PreserveSig] int Reserved50();
        [PreserveSig] int Reserved51();
    }
}
