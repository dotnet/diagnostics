// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "clru", Aliases = new[] { "u" }, Help = "Displays an annotated disassembly of a managed method.")]
public sealed class ClrUCommand(
    IServiceProvider services,
    RuntimeWrapper runtime,
    IRuntime runtimeInfo,
    ITarget target,
    IMemoryService memory)
    : SosDacCommandBase(services, runtime)
{
    [Option<bool>(Name = "-gcinfo", Help = "Interleave GC info with the disassembly.")]
    public bool WithGCInfo { get; set; }

    [Option<bool>(Name = "-ehinfo", Help = "Interleave EH info with the disassembly.")]
    public bool WithEHInfo { get; set; }

    [Option<bool>(Name = "-n", Help = "Suppress source line information.")]
    public bool SuppressLines { get; set; }

    [Option<bool>(Name = "-o", Help = "Display instruction offsets from the start of the method.")]
    public bool DisplayOffsets { get; set; }

    [Option<bool>(Name = "-il", Help = "Interleave MSIL instructions with the disassembly.")]
    public bool DisplayIL { get; set; }

    [Option<bool>(Name = "-map", Help = "Display the IL-to-native address map (requires -il).")]
    public bool DisplayILMap { get; set; }

    [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
    public bool DmlEnabled { get; set; }

    [Argument<string>(Name = "address", Help = "MethodDesc address or instruction pointer.")]
    public string? Address { get; set; }

    [FilterInvoke(Message = "Disassembly is not supported on this host.")]
    public static new bool FilterInvoke(IServiceProvider services) =>
        SosDacCommandBase.FilterInvoke(services) &&
        (services.GetService<INativeDebugControl>() is not null || services.GetService<INativeLldbServices>() is not null);

    public override unsafe void Invoke()
    {
        if (WarnIfMinidumpSafeMode())
        {
            return;
        }

        INativeDebugControl? control = Services.GetService<INativeDebugControl>();
        INativeDebugSymbols? dbgEngSymbols = Services.GetService<INativeDebugSymbols>();
        INativeLldbServices? lldbServices = Services.GetService<INativeLldbServices>();
        if (control is null && lldbServices is null)
        {
            throw new DiagnosticsException("Disassembly is not supported on this host.");
        }

        if (string.IsNullOrEmpty(Address) || !TryParseAddressOrExpression(Address, out ulong startAddress))
        {
            throw new DiagnosticsException($"Invalid parameter {Address}");
        }

        ClrUDisassembler disassembler = new(memory, target, control, dbgEngSymbols, lldbServices);
        ClrUInstructionAnnotator annotator = ClrUInstructionAnnotator.Create(Dac, memory, target, disassembler);

        bool upperCase = target.OperatingSystem == OSPlatform.Windows;
        int pointerSize = memory.PointerSize;

        ulong targetStartAddr = ToTargetAddress(startAddress, pointerSize);
        ClrDataAddress startDac = AsDacAddress(targetStartAddr);

        // Determine whether startAddress is a MethodDesc or an IP.
        ClrDataAddress methodDesc = startDac;
        DacpMethodDescData mdData = default;
        bool isMethodDesc = Dac.GetMethodDescData(methodDesc, 0, &mdData, 0, null, null) == 0;
        if (!isMethodDesc)
        {
            ClrDataAddress fromIp = 0;
            DacpCodeHeaderData ipHeader = default;
            if (Dac.GetMethodDescPtrFromIP(startDac, &fromIp) != 0 || fromIp == 0 ||
                Dac.GetCodeHeaderData(startDac, &ipHeader) != 0 || ipHeader.JITType == JitTypes.TYPE_UNKNOWN)
            {
                WriteLine("Unmanaged code");
                disassembler.UnassemblyUnmanaged(Console, targetStartAddr);
                return;
            }
            methodDesc = fromIp;
        }

        ulong methodDescTarget = ToTargetAddress(methodDesc, pointerSize);
        ClrDataAddress ipArg = targetStartAddr == methodDescTarget ? 0 : startDac;
        if (Dac.GetMethodDescData(methodDesc, ipArg, &mdData, 0, null, null) != 0)
        {
            WriteLine($"Failed to get method desc for {FormatDacAddress(targetStartAddr, pointerSize, upperCase)}.");
            return;
        }

        if (mdData.bHasNativeCode == 0)
        {
            WriteLine("Not jitted yet");
            return;
        }

        ClrDataAddress codeHeaderIp = targetStartAddr == methodDescTarget ? mdData.NativeCodeAddr : startDac;
        DacpCodeHeaderData codeHeader = default;
        if (Dac.GetCodeHeaderData(codeHeaderIp, &codeHeader) != 0)
        {
            WriteLine("Unable to get codeHeader information");
            return;
        }

        if (codeHeader.MethodStart == 0)
        {
            WriteLine("not a valid MethodDesc");
            return;
        }

        if (codeHeader.JITType == JitTypes.TYPE_UNKNOWN)
        {
            WriteLine("unknown Jit");
            return;
        }
        else if (codeHeader.JITType == JitTypes.TYPE_JIT)
        {
            WriteLine("Normal JIT generated code");
        }
        else if (codeHeader.JITType == JitTypes.TYPE_PJIT)
        {
            WriteLine("preJIT generated code");
        }

        WriteLine(Dac.GetMethodName(methodDesc) ?? string.Empty);

        ClrDataILAddressMap[]? ilMap = null;
        if (DisplayIL)
        {
            if (TryGetILAddressMap(codeHeader.MethodStart, out ilMap))
            {
                if (DisplayILMap && ilMap is not null)
                {
                    foreach (ClrDataILAddressMap entry in ilMap)
                    {
                        WriteLine($"{entry.ilOffset:x8} {FormatDacAddress(entry.startAddress, pointerSize, upperCase)} {FormatDacAddress(entry.endAddress, pointerSize, upperCase)}");
                    }
                }
            }
            else if (DisplayILMap || DisplayIL)
            {
                WriteLine("Failed to get IL address map, proceeding without IL map");
            }
        }

        if (mdData.bIsDynamic != 0 && mdData.managedDynamicMethodObject != 0)
        {
            WriteLine("Disassembly of dynamic methods is not supported");
            return;
        }

        List<IDisassemblyInterleaver> interleavers = [];
        if (!SuppressLines && SourceLineInterleaver.TryCreate(Services, disassembler, out SourceLineInterleaver? sourceLineInterleaver))
        {
            interleavers.Add(sourceLineInterleaver);
        }

        if (DisplayIL && ilMap is { Length: > 0 } && (mdData.MDToken & 0x00ffffff) != 0)
        {
            if (ILInterleaver.TryCreate(Dac, memory, mdData, ilMap, pointerSize, Console.CancellationToken, out ILInterleaver? ilInterleaver))
            {
                interleavers.Add(ilInterleaver);
            }
            else
            {
                WriteLine("Failed to gather IL data");
            }
        }

        if (WithGCInfo)
        {
            if (GCInfoInterleaver.TryCreate(Dac, memory, target, runtimeInfo, codeHeader, Console.CancellationToken, out GCInfoInterleaver? gcInfoInterleaver))
            {
                interleavers.Add(gcInfoInterleaver);
            }
            else
            {
                WriteLine("Failed to gather GCInfo data");
            }
        }

        if (WithEHInfo)
        {
            if (EHInfoInterleaver.TryCreate(Dac, target.Architecture, codeHeader.MethodStart, Console.CancellationToken, out EHInfoInterleaver? ehInfoInterleaver))
            {
                interleavers.Add(ehInfoInterleaver);
            }
            else
            {
                WriteLine("Failed to gather EHInfo data");
            }
        }

        ulong methodStart = ToTargetAddress(codeHeader.MethodStart, pointerSize);
        ulong coldStart = ToTargetAddress(codeHeader.ColdRegionStart, pointerSize);
        if (coldStart != 0)
        {
            WriteLine($"Begin {FormatDacAddress(methodStart, pointerSize, upperCase)}, size {codeHeader.HotRegionSize:x}. Cold region begin {FormatDacAddress(coldStart, pointerSize, upperCase)}, size {codeHeader.ColdRegionSize:x}");
        }
        else
        {
            WriteLine($"Begin {FormatDacAddress(methodStart, pointerSize, upperCase)}, size {codeHeader.MethodSize:x}");
        }

        ulong gcStressCopy = ToTargetAddress(mdData.GCStressCodeCopy, pointerSize);
        if (coldStart == 0)
        {
            WriteRegion(disassembler, annotator, interleavers, methodStart, methodStart + codeHeader.MethodSize, targetStartAddr, gcStressCopy);
        }
        else
        {
            WriteLine("Hot region:");
            WriteRegion(disassembler, annotator, interleavers, methodStart, methodStart + codeHeader.HotRegionSize, targetStartAddr, gcStressCopy);

            WriteLine("Cold region:");
            WriteRegion(
                disassembler,
                annotator,
                interleavers,
                coldStart,
                coldStart + codeHeader.ColdRegionSize,
                targetStartAddr,
                gcStressCopy != 0 ? gcStressCopy + codeHeader.HotRegionSize : 0,
                methodOffsetBase: codeHeader.HotRegionSize);
        }
    }

    private void WriteRegion(
        ClrUDisassembler disassembler,
        ClrUInstructionAnnotator annotator,
        IReadOnlyList<IDisassemblyInterleaver> interleavers,
        ulong ipBegin,
        ulong ipEnd,
        ulong ipAskedFor,
        ulong gcStressCopy,
        ulong methodOffsetBase = 0)
    {
        ulong lastEndIp = ipBegin;
        bool isArm = target.Architecture == Architecture.Arm;

        IEnumerable<AnnotatedInstruction> instructions = annotator.Annotate(
            disassembler.Disassemble(ipBegin, ipEnd, gcStressCopy, Console.CancellationToken));

        foreach (AnnotatedInstruction annotated in instructions)
        {
            DisassembledInstruction inst = annotated.Instruction;
            ulong offset = inst.Address - ipBegin;

            foreach (IDisassemblyInterleaver interleaver in interleavers)
            {
                interleaver.WriteBeforeInstruction(Console, inst.Address, offset, offset + methodOffsetBase);
            }

            bool isTargetIp = isArm
                ? (inst.Address & ~1UL) == (ipAskedFor & ~1UL)
                : inst.Address == ipAskedFor;
            if (isTargetIp)
            {
                Console.Write(">>> ");
            }

            if (DisplayOffsets)
            {
                Console.Write($"{offset:x4} ");
            }

            Console.Write(inst.Text);
            if (annotated.Annotation is not null)
            {
                Console.Write(annotated.Annotation);
            }
            WriteLine();
            lastEndIp = inst.NextAddress;
        }

        ulong endOffset = lastEndIp - ipBegin;
        foreach (IDisassemblyInterleaver interleaver in interleavers)
        {
            interleaver.WriteAfterRegion(Console, endOffset, endOffset + methodOffsetBase);
        }
    }

    private bool TryGetILAddressMap(ClrDataAddress methodStart, out ClrDataILAddressMap[]? map)
    {
        map = null;
        return Dac is IXCLRDataProcess clrData &&
            clrData.TryGetMethodInstance(methodStart, out IXCLRDataMethodInstance? methodInstance) &&
            methodInstance.TryGetILAddressMap(out map);
    }
}
