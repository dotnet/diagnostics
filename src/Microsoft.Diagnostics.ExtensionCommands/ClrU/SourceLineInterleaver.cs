// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class SourceLineInterleaver : IDisassemblyInterleaver
{
    private readonly ManagedSourceLineService _sourceLines;
    private int _curLine = -1;

    private SourceLineInterleaver(ManagedSourceLineService sourceLines) => _sourceLines = sourceLines;

    public static bool TryCreate(IServiceProvider services, ClrUDisassembler disassembler, [NotNullWhen(true)] out SourceLineInterleaver? interleaver)
    {
        if (disassembler.HasLoadLinesSymbolOption() && services.GetService<ManagedSourceLineService>() is { } sourceLines)
        {
            interleaver = new SourceLineInterleaver(sourceLines);
            return true;
        }

        interleaver = null;
        return false;
    }

    public void WriteBeforeInstruction(IConsoleService console, ulong address, ulong regionOffset, ulong methodOffset)
    {
        if (_sourceLines.TryGetSourceLine(address, out string? fileName, out int lineNum) &&
            !string.IsNullOrEmpty(fileName) &&
            lineNum != _curLine)
        {
            _curLine = lineNum;
            console.WriteLine();
            console.WriteLine($"{fileName} @ {lineNum}:");
        }
    }

    public void WriteAfterRegion(IConsoleService console, ulong endRegionOffset, ulong endMethodOffset) => _curLine = -1;
}
