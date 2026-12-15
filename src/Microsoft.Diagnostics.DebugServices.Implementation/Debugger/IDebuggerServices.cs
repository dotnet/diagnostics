// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    internal enum DebuggerOperatingSystem
    {
        Unknown = 0,
        Windows = 1,
        Linux = 2,
        OSX = 3,
    }

    internal delegate void ExecuteHostCommandCallback(DEBUG_OUTPUT mask, string text);

    internal interface IDebuggerServices : IDisposable
    {
        INativeDebugSymbols3? DebugSymbols { get; }

        INativeDebugAdvanced2? DebugAdvanced { get; }

        HResult GetOperatingSystem(out DebuggerOperatingSystem operatingSystem);

        HResult GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier);

        HResult GetProcessorType(out IMAGE_FILE_MACHINE type);

        HResult AddCommand(string command, string help, IEnumerable<string> aliases);

        void OutputString(DEBUG_OUTPUT mask, string message);

        HResult ReadVirtual(ulong offset, Span<byte> buffer, out int bytesRead);

        HResult WriteVirtual(ulong offset, Span<byte> buffer, out int bytesWritten);

        HResult GetNumberModules(out uint loaded, out uint unloaded);

        HResult GetModuleName(int index, out string imageName);

        HResult GetModuleInfo(int index, out ulong moduleBase, out ulong moduleSize, out uint timestamp, out uint checksum);

        HResult GetModuleVersionInformation(int index, out VS_FIXEDFILEINFO fileInfo);

        HResult GetModuleVersionString(int index, out string version);

        HResult GetNumberThreads(out uint number);

        HResult GetThreadIdsByIndex(uint start, uint count, uint[] ids, uint[] sysIds);

        HResult GetThreadContext(uint threadId, uint contextFlags, byte[] context);

        HResult GetCurrentProcessId(out uint processId);

        HResult GetCurrentThreadId(out uint threadId);

        HResult SetCurrentThreadId(uint threadId);

        HResult GetThreadTeb(uint threadId, out ulong teb);

        HResult VirtualUnwind(uint threadId, Span<byte> context);

        HResult GetSymbolPath(out string symbolPath);

        HResult GetSymbolByOffset(int moduleIndex, ulong address, out string symbol, out ulong displacement);

        HResult GetOffsetBySymbol(int moduleIndex, string symbol, out ulong address);

        HResult GetTypeId(int moduleIndex, string typeName, out ulong typeId);

        HResult GetFieldOffset(int moduleIndex, ulong typeId, string typeName, string fieldName, out uint offset);

        int GetOutputWidth();

        bool SupportsDml { get; }

        void OutputDmlString(DEBUG_OUTPUT mask, string message);

        HResult AddModuleSymbol(string symbolFileName);

        HResult GetLastException(out uint processId, out int threadId, out EXCEPTION_RECORD64 exceptionRecord);

        void FlushCheck();

        IReadOnlyList<string> ExecuteHostCommand(string commandLine, DEBUG_OUTPUT interestMask = DEBUG_OUTPUT.NORMAL);

        void ExecuteHostCommand(string commandLine, ExecuteHostCommandCallback outputCallback);

        HResult GetDacSignatureVerificationSettings(out bool value);
    }
}
