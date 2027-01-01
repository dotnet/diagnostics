// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class ILInterleaver : IDisassemblyInterleaver
{
    private readonly record struct MappedILBlock(ulong StartAddress, ulong EndAddress, List<string> Lines);

    private readonly List<MappedILBlock> _blocks;

    private ILInterleaver(List<MappedILBlock> blocks)
    {
        _blocks = blocks;
    }

    public static unsafe bool TryCreate(
        ISOSDacInterface dac,
        IMemoryService memory,
        DacpMethodDescData method,
        ClrDataILAddressMap[]? map,
        int pointerSize,
        CancellationToken cancellationToken,
        [NotNullWhen(true)] out ILInterleaver? interleaver)
    {
        interleaver = null;
        if (map is null || map.Length == 0 || (method.MDToken & 0x00ffffff) == 0)
        {
            return false;
        }

        ulong body = 0;
        DacpProfilerILData profilerIl = default;
        if (dac is ISOSDacInterface7 profiler &&
            profiler.GetProfilerModifiedILInformation(method.MethodDescPtr, &profilerIl) >= 0 &&
            profilerIl.type == DacpProfilerILData.ModificationType.ILModified)
        {
            body = profilerIl.il;
        }

        if (!dac.TryGetMetaDataImport(method.ModulePtr, out IMetaDataImport? metadata))
        {
            return false;
        }

        if (body == 0)
        {
            uint rva = 0;
            ClrDataAddress ilAddress = 0;
            if (metadata.GetRVA(method.MDToken, &rva, null) < 0 || rva == 0 ||
                dac.GetILForModule(method.ModulePtr, (int)rva, &ilAddress) != 0 || ilAddress == 0)
            {
                return false;
            }
            body = ilAddress;
        }

        ulong targetBody = ToTargetAddress(body, pointerSize);
        List<MappedILBlock> blocks = [];
        int? lastOffset = null;
        try
        {
            SosIlDecoder.MethodBody methodBody = SosIlDecoder.ReadMethodBody(memory, targetBody, cancellationToken);
            foreach (SosIlDecoder.DecodedLine line in SosIlDecoder.Decode(methodBody.Code, new SosIlMetadataTokens(metadata).Resolve, methodBody.Regions, cancellationToken))
            {
                if (line.Offset != lastOffset && TryFindMapRange(map, (uint)line.Offset, pointerSize, out ulong startAddr, out ulong endAddr))
                {
                    blocks.Add(new MappedILBlock(startAddr, endAddr, [line.Text]));
                }
                else if (blocks.Count > 0)
                {
                    blocks[^1].Lines.Add(line.Text);
                }
                lastOffset = line.Offset;
            }
        }
        catch (DiagnosticsException)
        {
            return false;
        }

        interleaver = new ILInterleaver(blocks);
        return true;
    }

    public void WriteBeforeInstruction(IConsoleService console, ulong address, ulong regionOffset, ulong methodOffset)
    {
        for (int i = 0; i < _blocks.Count; i++)
        {
            MappedILBlock block = _blocks[i];
            if (address >= block.StartAddress && address < block.EndAddress)
            {
                foreach (string line in block.Lines)
                {
                    console.WriteLine(line);
                }
                _blocks.RemoveAt(i);
                break;
            }
        }
    }

    public void WriteAfterRegion(IConsoleService console, ulong endRegionOffset, ulong endMethodOffset)
    {
    }

    private static bool TryFindMapRange(ClrDataILAddressMap[] map, uint ilOffset, int pointerSize, out ulong startAddress, out ulong endAddress)
    {
        for (int i = 0; i < map.Length; i++)
        {
            if (map[i].ilOffset == ilOffset && map[i].endAddress > map[i].startAddress)
            {
                startAddress = ToTargetAddress(map[i].startAddress, pointerSize);
                endAddress = ToTargetAddress(map[i].endAddress, pointerSize);
                return true;
            }
        }
        startAddress = 0;
        endAddress = 0;
        return false;
    }
}
