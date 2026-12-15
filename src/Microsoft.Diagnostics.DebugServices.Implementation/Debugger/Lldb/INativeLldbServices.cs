// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct DebuggerStackFrame
    {
        public readonly ulong InstructionPointer;
        public readonly ulong StackPointer;
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("2E6C569A-9E14-4DA4-9DFC-CDB73A532566")]
    public unsafe partial interface INativeLldbServices
    {
        [PreserveSig]
        int GetOperatingSystem(out int operatingSystem);

        [PreserveSig]
        int GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier);

        [PreserveSig]
        int GetProcessorType(out IMAGE_FILE_MACHINE type);

        [PreserveSig]
        int AddCommand(byte* command, byte* help, IntPtr* aliases, int numberOfAliases);

        [PreserveSig]
        void OutputString(DEBUG_OUTPUT mask, byte* message);

        [PreserveSig]
        int ReadVirtual(ulong offset, byte* buffer, uint bufferSize, out int bytesRead);

        [PreserveSig]
        int WriteVirtual(ulong offset, byte* buffer, uint bufferSize, out int bytesWritten);

        [PreserveSig]
        int GetNumberModules(out uint loaded, out uint unloaded);

        [PreserveSig]
        int GetModuleByIndex(uint index, out ulong baseAddress);

        [PreserveSig]
        int GetModuleNames(
            uint index,
            ulong baseAddress,
            byte* imageNameBuffer,
            uint imageNameBufferSize,
            out uint imageNameSize,
            byte* moduleNameBuffer,
            uint moduleNameBufferSize,
            uint* moduleNameSize,
            byte* loadedImageNameBuffer,
            uint loadedImageNameBufferSize,
            uint* loadedImageNameSize);

        [PreserveSig]
        int GetModuleInfo(uint index, out ulong moduleBase, out ulong moduleSize, out uint timestamp, out uint checksum);

        [PreserveSig]
        int GetModuleVersionInformation(uint index, ulong baseAddress, byte* item, byte* buffer, uint bufferSize, uint* versionInfoSize);

        [PreserveSig]
        int GetModuleByModuleName(byte* name, uint startIndex, out uint index, out ulong baseAddress);

        [PreserveSig]
        int GetNumberThreads(out uint number);

        [PreserveSig]
        int GetThreadIdsByIndex(uint start, uint count, uint* ids, uint* sysIds);

        [PreserveSig]
        int GetThreadContextBySystemId(uint sysId, uint contextFlags, uint contextSize, byte* context);

        [PreserveSig]
        int GetCurrentProcessSystemId(out uint sysId);

        [PreserveSig]
        int GetCurrentThreadSystemId(out uint sysId);

        [PreserveSig]
        int SetCurrentThreadSystemId(uint sysId);

        [PreserveSig]
        int GetThreadTeb(uint sysId, out ulong teb);

        [PreserveSig]
        int VirtualUnwind(uint threadId, int contextSize, byte* context);

        [PreserveSig]
        int GetSymbolPath(byte* buffer, uint bufferSize, out uint pathSize);

        [PreserveSig]
        int GetSymbolByOffset(int moduleIndex, ulong offset, byte* nameBuffer, int nameBufferSize, out uint nameSize, out ulong displacement);

        [PreserveSig]
        int GetOffsetBySymbol(int moduleIndex, byte* name, out ulong offset);

        [PreserveSig]
        int GetTypeId(int moduleIndex, byte* typeName, out ulong typeId);

        [PreserveSig]
        int GetFieldOffset(int moduleIndex, byte* typeName, ulong typeId, byte* fieldName, out uint offset);

        [PreserveSig]
        uint GetOutputWidth();

        [PreserveSig]
        int SupportsDml(uint* supported);

        [PreserveSig]
        void OutputDmlString(DEBUG_OUTPUT mask, byte* message);

        [PreserveSig]
        int AddModuleSymbol(IntPtr param, byte* symbolFileName);

        [PreserveSig]
        int GetLastEventInformation(
            out uint type,
            out uint processId,
            out int threadId,
            void* extraInformation,
            int extraInformationSize,
            uint* extraInformationUsed,
            byte* description,
            int descriptionSize,
            uint* descriptionUsed);

        [PreserveSig]
        void FlushCheck();

        [PreserveSig]
        int ExecuteHostCommand(byte* commandLine, IntPtr callback);

        [PreserveSig]
        int GetDacSignatureVerificationSettings(int* dacSignatureVerificationEnabled);

        [PreserveSig]
        int GetDebuggerStackTrace(uint threadId, DebuggerStackFrame* frames, int maxFrames, out uint framesFilled);

        [PreserveSig]
        int EvaluateExpression(byte* expression, out ulong value);

        [PreserveSig]
        int SetExceptionCallback(IntPtr callback);

        [PreserveSig]
        int ClearExceptionCallback();

        [PreserveSig]
        int SetRuntimeLoadedCallback(IntPtr callback);

        [PreserveSig]
        int Execute(uint outputControl, byte* command, uint flags);

        [PreserveSig]
        int Disassemble(ulong offset, uint flags, IntPtr buffer, uint bufferSize, out uint disassemblySize, out ulong endOffset);

        [PreserveSig]
        int GetSymbolOptions(out uint options);

        [PreserveSig]
        int GetNameByOffset(ulong offset, byte* nameBuffer, uint nameBufferSize, out uint nameSize, out ulong displacement);

        [PreserveSig]
        int GetLineByOffset(ulong offset, out uint line, byte* buffer, uint bufferSize, out uint size, out ulong displacement);

        [PreserveSig]
        int GetSourceFileLineOffsets(byte* file, ulong* buffer, uint bufferLines, out uint fileLines);

        [PreserveSig]
        int FindSourceFile(uint startElement, byte* file, uint flags, out uint foundElement, byte* buffer, uint bufferSize, out uint foundSize);
    }
}
