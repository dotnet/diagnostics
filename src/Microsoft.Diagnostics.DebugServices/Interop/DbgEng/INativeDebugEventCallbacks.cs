// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

[GeneratedComInterface]
[Guid("337be28b-5036-4d72-b6bf-c45fbb9f2eaa")]
public unsafe partial interface INativeDebugEventCallbacks
{
    [PreserveSig] int GetInterestMask(out DEBUG_EVENT mask);
    [PreserveSig] int Breakpoint(IntPtr breakpoint);
    [PreserveSig] int Exception(EXCEPTION_RECORD64* record, uint firstChance);
    [PreserveSig] int CreateThread(ulong handle, ulong dataOffset, ulong startOffset);
    [PreserveSig] int ExitThread(uint exitCode);
    [PreserveSig] int CreateProcess(ulong imageFileHandle, ulong handle, ulong baseOffset, uint moduleSize, byte* moduleName, byte* imageName, uint checksum, uint timeDateStamp, ulong initialThreadHandle, ulong threadDataOffset, ulong startOffset);
    [PreserveSig] int ExitProcess(uint exitCode);
    [PreserveSig] int LoadModule(ulong imageFileHandle, ulong baseOffset, uint moduleSize, byte* moduleName, byte* imageName, uint checksum, uint timeDateStamp);
    [PreserveSig] int UnloadModule(byte* imageBaseName, ulong baseOffset);
    [PreserveSig] int SystemError(uint error, uint level);
    [PreserveSig] int SessionStatus(DEBUG_SESSION status);
    [PreserveSig] int ChangeDebuggeeState(DEBUG_CDS flags, ulong argument);
    [PreserveSig] int ChangeEngineState(DEBUG_CES flags, ulong argument);
    [PreserveSig] int ChangeSymbolState(DEBUG_CSS flags, ulong argument);
}
