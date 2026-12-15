// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Microsoft.Diagnostics.ExtensionCommands.Output;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class GCInfoInterleaver : IDisassemblyInterleaver
{
    private readonly record struct GCInfoLine(ulong? Offset, string Text);

    private readonly GCInfoLine[] _lines;
    private int _index;

    private GCInfoInterleaver(GCInfoLine[] lines) => _lines = lines;

    public static bool TryCreate(
        ISOSDacInterface dac,
        IMemoryService memory,
        ITarget target,
        IRuntime runtimeInfo,
        DacpCodeHeaderData codeHeader,
        CancellationToken cancellationToken,
        [NotNullWhen(true)] out GCInfoInterleaver? interleaver)
    {
        interleaver = null;
        using StringWriter writer = new();
        TextWriterConsole buffer = new(writer, cancellationToken);

        int hr = GCInfoData.TryCreateFromInterface18(dac, target.Architecture, codeHeader.MethodStart, out GCInfoData? gcInfo);
        if (hr == HResult.S_OK && gcInfo is not null)
        {
            GCInfoFormatter.Write(buffer, target.Architecture, gcInfo, printHeader: false);
            interleaver = new GCInfoInterleaver(ParseLines(writer.ToString()));
            return true;
        }
        if (hr != HResult.S_FALSE)
        {
            return false;
        }

        ulong gcInfoTargetAddr = ClrDataAddressHelpers.ToTargetAddress(codeHeader.GCInfo, memory.PointerSize);
        RawGCInfoDecoder.Dump(buffer, memory, target.Architecture, gcInfoTargetAddr, RawGCInfoDecoder.GetGCInfoVersion(runtimeInfo), printHeader: false);
        interleaver = new GCInfoInterleaver(ParseLines(writer.ToString()));
        return true;
    }

    public void WriteBeforeInstruction(IConsoleService console, ulong address, ulong regionOffset, ulong methodOffset) =>
        DumpThrough(console, methodOffset);

    public void WriteAfterRegion(IConsoleService console, ulong endRegionOffset, ulong endMethodOffset) =>
        DumpThrough(console, endMethodOffset);

    private void DumpThrough(IConsoleService console, ulong curOffset)
    {
        while (_index < _lines.Length)
        {
            GCInfoLine line = _lines[_index];
            if (line.Offset is ulong ofs && ofs > curOffset)
            {
                break;
            }
            console.WriteLine(line.Text);
            _index++;
        }
    }

    private static GCInfoLine[] ParseLines(string gcInfoText)
    {
        string normalized = gcInfoText.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.EndsWith('\n'))
        {
            normalized = normalized[..^1];
        }
        if (normalized.Length == 0)
        {
            return [];
        }

        string[] rawLines = normalized.Split('\n');
        GCInfoLine[] parsed = new GCInfoLine[rawLines.Length];
        for (int i = 0; i < rawLines.Length; i++)
        {
            string raw = rawLines[i];
            ulong? offset = TryParseLeadingHexOffset(raw, out ulong ofs) ? ofs : null;
            parsed[i] = new GCInfoLine(offset, raw);
        }
        return parsed;
    }

    private static bool TryParseLeadingHexOffset(ReadOnlySpan<char> line, out ulong value)
    {
        line = line.TrimStart();
        int end = line.IndexOfAny(' ', '\t');
        if (end > 0)
        {
            return ulong.TryParse(line[..end], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
        value = 0;
        return false;
    }
}
