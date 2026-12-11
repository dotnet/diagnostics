// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace SOS.Hosting.Interop
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("2E6C569A-9E14-4DA4-9DFC-CDB73A532566")]
    public partial interface INativeLldbServices
    {
        // ILLDBServices slots preceding GetLineByOffset, numbered including IUnknown.
        [PreserveSig] int Reserved03();
        [PreserveSig] int Reserved04();
        [PreserveSig] int Reserved05();
        [PreserveSig] int SetExceptionCallback(IntPtr callback);
        [PreserveSig] int ClearExceptionCallback();
        [PreserveSig] int Reserved08();
        [PreserveSig] int Reserved09();
        [PreserveSig] int Reserved10();
        [PreserveSig] int Reserved11();
        [PreserveSig] int Reserved12();
        [PreserveSig] unsafe int Execute(uint outputControl, byte* command, uint flags);
        [PreserveSig] int Reserved14();
        [PreserveSig] int Disassemble(ulong offset, uint flags, IntPtr buffer, uint bufferSize, out uint disassemblySize, out ulong endOffset);
        [PreserveSig] int Reserved16();
        [PreserveSig] int Reserved17();
        [PreserveSig] int Reserved18();
        [PreserveSig] int GetSymbolOptions(out uint options);
        [PreserveSig] unsafe int GetNameByOffset(ulong offset, byte* nameBuffer, uint nameBufferSize, out uint nameSize, out ulong displacement);
        [PreserveSig] int Reserved21();
        [PreserveSig] int Reserved22();
        [PreserveSig] int Reserved23();
        [PreserveSig] int Reserved24();
        [PreserveSig] int Reserved25();
        [PreserveSig] unsafe int GetLineByOffset(ulong offset, out uint line, byte* buffer, uint bufferSize, out uint size, out ulong displacement);
        [PreserveSig] unsafe int GetSourceFileLineOffsets(byte* file, ulong* buffer, uint bufferLines, out uint fileLines);
        [PreserveSig] unsafe int FindSourceFile(uint startElement, byte* file, uint flags, out uint foundElement, byte* buffer, uint bufferSize, out uint foundSize);
    }
}
