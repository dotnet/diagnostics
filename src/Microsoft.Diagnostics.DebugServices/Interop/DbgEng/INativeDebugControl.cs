// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("5182e668-105e-416e-ad92-24ef800424ba")]
    public unsafe partial interface INativeDebugControl
    {
        // Reserved methods preserve the dbgeng.h vtable layout. Do not call them.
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
        [PreserveSig] int OutputVaList(DEBUG_OUTPUT mask, byte* format, IntPtr args);
        [PreserveSig] int Reserved16();
        [PreserveSig] int ControlledOutputVaList(DEBUG_OUTCTL outputControl, DEBUG_OUTPUT mask, byte* format, IntPtr args);
        [PreserveSig] int Reserved18();
        [PreserveSig] int Reserved19();
        [PreserveSig] int Reserved20();
        [PreserveSig] int Reserved21();
        [PreserveSig] int Reserved22();
        [PreserveSig] int Reserved23();
        [PreserveSig] int Reserved24();
        [PreserveSig] int Reserved25();
        [PreserveSig] int Disassemble(ulong offset, DEBUG_DISASM flags, IntPtr buffer, uint bufferSize, out uint size, out ulong endOffset);
        [PreserveSig] int Reserved27();
        [PreserveSig] int Reserved28();
        [PreserveSig] int Reserved29();
        [PreserveSig] int Reserved30();
        [PreserveSig] int GetStackTrace(ulong frameOffset, ulong stackOffset, ulong instructionOffset, DEBUG_STACK_FRAME* frames, uint frameSize, uint* framesFilled);
        [PreserveSig] int Reserved32();
        [PreserveSig] int Reserved33();
        [PreserveSig] int GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier);
        [PreserveSig] int Reserved35();
        [PreserveSig] int GetExecutingProcessorType(out IMAGE_FILE_MACHINE type);
        [PreserveSig] int Reserved37();
        [PreserveSig] int Reserved38();
        [PreserveSig] int Reserved39();
        [PreserveSig] int GetSystemVersion(
            out uint platformId,
            out uint major,
            out uint minor,
            byte* servicePackString,
            int servicePackStringSize,
            uint* servicePackStringUsed,
            out uint servicePackNumber,
            byte* buildString,
            int buildStringSize,
            uint* buildStringUsed);
        [PreserveSig] int GetPageSize(out uint size);
        [PreserveSig] int Reserved42();
        [PreserveSig] int Reserved43();
        [PreserveSig] int Reserved44();
        [PreserveSig] int Reserved45();
        [PreserveSig] int Reserved46();
        [PreserveSig] int GetEffectiveProcessorType(out IMAGE_FILE_MACHINE type);
        [PreserveSig] int Reserved48();
        [PreserveSig] int GetExecutionStatus(out DEBUG_STATUS status);
        [PreserveSig] int SetExecutionStatus(DEBUG_STATUS status);
        [PreserveSig] int Reserved51();
        [PreserveSig] int Reserved52();
        [PreserveSig] int GetEngineOptions(out DEBUG_ENGOPT options);
        [PreserveSig] int Reserved54();
        [PreserveSig] int Reserved55();
        [PreserveSig] int Reserved56();
        [PreserveSig] int Reserved57();
        [PreserveSig] int Reserved58();
        [PreserveSig] int Reserved59();
        [PreserveSig] int Reserved60();
        [PreserveSig] int Reserved61();
        [PreserveSig] int Reserved62();
        [PreserveSig] int Evaluate(byte* expression, DEBUG_VALUE_TYPE desiredType, out DEBUG_VALUE value, out uint remainderIndex);
        [PreserveSig] int Reserved64();
        [PreserveSig] int Reserved65();
        [PreserveSig] unsafe int Execute(DEBUG_OUTCTL outputControl, byte* command, DEBUG_EXECUTE flags);
        [PreserveSig] int Reserved67();
        [PreserveSig] int Reserved68();
        [PreserveSig] int Reserved69();
        [PreserveSig] int Reserved70();
        [PreserveSig] int Reserved71();
        [PreserveSig] int Reserved72();
        [PreserveSig] int Reserved73();
        [PreserveSig] int Reserved74();
        [PreserveSig] int Reserved75();
        [PreserveSig] int Reserved76();
        [PreserveSig] int Reserved77();
        [PreserveSig] int Reserved78();
        [PreserveSig] int Reserved79();
        [PreserveSig] int Reserved80();
        [PreserveSig] int GetNumberEventFilters(out uint specificEvents, out uint specificExceptions, out uint arbitraryExceptions);
        [PreserveSig] int Reserved82();
        [PreserveSig] unsafe int GetEventFilterCommand(uint index, byte* buffer, int bufferSize, out uint commandSize);
        [PreserveSig] unsafe int SetEventFilterCommand(uint index, byte* command);
        [PreserveSig] int Reserved85();
        [PreserveSig] int Reserved86();
        [PreserveSig] int Reserved87();
        [PreserveSig] int Reserved88();
        [PreserveSig] unsafe int GetExceptionFilterParameters(uint count, uint* codes, uint start, DEBUG_EXCEPTION_FILTER_PARAMETERS* parameters);
        [PreserveSig] unsafe int SetExceptionFilterParameters(uint count, DEBUG_EXCEPTION_FILTER_PARAMETERS* parameters);
        [PreserveSig] int Reserved91();
        [PreserveSig] int Reserved92();
        [PreserveSig] int WaitForEvent(DEBUG_WAIT flags, uint timeout);
        [PreserveSig] unsafe int GetLastEventInformation(
            out DEBUG_EVENT type,
            out uint processId,
            out uint threadId,
            void* extraInformation,
            uint extraInformationSize,
            uint* extraInformationUsed,
            byte* description,
            uint descriptionSize,
            uint* descriptionUsed);
    }
}
