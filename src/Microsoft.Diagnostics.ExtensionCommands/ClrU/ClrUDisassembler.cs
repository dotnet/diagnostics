// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal readonly record struct DisassembledInstruction(ulong Address, ulong NextAddress, string Text, ulong SourceAddress)
{
    public bool IsGcStress => SourceAddress != Address;
}

internal sealed class ClrUDisassembler
{
    private const uint SYMOPT_LOAD_LINES = 0x00000010;

    private readonly ITarget _target;
    private readonly INativeDebugControl? _control;
    private readonly INativeDebugSymbols? _dbgEngSymbols;
    private readonly INativeLldbServices? _lldbServices;
    private readonly int _pointerSize;
    private readonly bool _is64Bit;
    private readonly bool _isDbgEng;

    public ClrUDisassembler(
        IMemoryService memory,
        ITarget target,
        INativeDebugControl? control,
        INativeDebugSymbols? dbgEngSymbols,
        INativeLldbServices? lldbServices)
    {
        _target = target;
        _control = control;
        _dbgEngSymbols = dbgEngSymbols;
        _lldbServices = lldbServices;
        _pointerSize = memory.PointerSize;
        _is64Bit = _pointerSize == 8;
        _isDbgEng = target.Host.HostType == HostType.DbgEng;
    }

    public bool HasLoadLinesSymbolOption()
    {
        if (_dbgEngSymbols is not null && _dbgEngSymbols.GetSymbolOptions(out SYMOPT options) >= 0)
        {
            return ((uint)options & SYMOPT_LOAD_LINES) != 0;
        }
        if (_lldbServices is not null && _lldbServices.GetSymbolOptions(out uint lldbOptions) >= 0)
        {
            return (lldbOptions & SYMOPT_LOAD_LINES) != 0;
        }
        return false;
    }

    public void UnassemblyUnmanaged(IConsoleService console, ulong ip)
    {
        ulong currentIp = ToClrDataAddress(ip, _pointerSize);
        for (int i = 0; i < 10; i++)
        {
            console.CancellationToken.ThrowIfCancellationRequested();
            if (!TryDisassembleRaw(currentIp, out string line, out ulong nextIp) || nextIp <= currentIp)
            {
                break;
            }
            console.Write(line);
            currentIp = nextIp;
        }
    }

    public IEnumerable<DisassembledInstruction> Disassemble(
        ulong ipBegin,
        ulong ipEnd,
        ulong gcStressCodeCopy,
        CancellationToken cancellationToken)
    {
        ulong ip = ipBegin;
        while (ip < ipEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ulong instrAddr = ip;
            string line = DisassembleSingle(ref ip);
            if (ip <= instrAddr)
            {
                break;
            }

            ulong sourceAddr = instrAddr;
            if (gcStressCodeCopy != 0 && IsGcStressInstruction(line))
            {
                ulong origInstrAddr = gcStressCodeCopy + (instrAddr - ipBegin);
                ulong origIp = origInstrAddr;
                string origLine = DisassembleSingle(ref origIp);
                if (origIp > origInstrAddr)
                {
                    ip = instrAddr + (origIp - origInstrAddr);
                    int pos = 0;
                    SkipToken(origLine, ref pos);
                    line = $"{FormatInstructionAddress(instrAddr)}{origLine[pos..]}";
                    sourceAddr = origInstrAddr;
                }
            }

            yield return new DisassembledInstruction(instrAddr, ip, line, sourceAddr);
        }
    }

    public string DisassembleSingle(ref ulong ip)
    {
        ulong dacIp = ToClrDataAddress(ip, _pointerSize);
        if (!TryDisassembleRaw(dacIp, out string line, out ulong nextDacIp))
        {
            return string.Empty;
        }
        ip = ToTargetAddress(nextDacIp, _pointerSize);
        int nl = line.LastIndexOf('\n');
        if (nl >= 0)
        {
            line = line[..nl];
            if (line.EndsWith('\r'))
            {
                line = line[..^1];
            }
        }
        return line;
    }

    public bool TryGetNameByOffset(ulong address, [NotNullWhen(true)] out string? symbol)
    {
        ulong dacAddr = ToClrDataAddress(address, _pointerSize);
        if (_dbgEngSymbols is not null)
        {
            return _dbgEngSymbols.TryGetNameByOffset(dacAddr, out symbol);
        }
        if (_lldbServices is not null)
        {
            return _lldbServices.TryGetNameByOffset(dacAddr, out symbol);
        }
        symbol = null;
        return false;
    }

    private bool IsGcStressInstruction(string line)
    {
        int pos = 0;
        SkipToken(line, ref pos);

        switch (_target.Architecture)
        {
            case Architecture.X86:
            case Architecture.X64:
                SkipToken(line, ref pos);
                return StartsWithAt(line, pos, "hlt") || StartsWithAt(line, pos, "cli") || StartsWithAt(line, pos, "sti");
            case Architecture.Arm64:
                return StartsWithAt(line, pos, "badc0de0") || StartsWithAt(line, pos, "badc0de1") || StartsWithAt(line, pos, "badc0de2");
            case Architecture.Arm:
                return StartsWithAt(line, pos, "de00 ") || StartsWithAt(line, pos, "de01 ") || StartsWithAt(line, pos, "de02 ") ||
                    StartsWithAt(line, pos, "f7f0a001") || StartsWithAt(line, pos, "f7f0a002") || StartsWithAt(line, pos, "f7f0a003");
            case (Architecture)6: // LoongArch64
                return StartsWithAt(line, pos, "ffffff0f") || StartsWithAt(line, pos, "ffffff0e") || StartsWithAt(line, pos, "ffffff0d");
            default:
                return false;
        }
    }

    private string FormatInstructionAddress(ulong instrAddr)
    {
        if (_is64Bit)
        {
            return _isDbgEng
                ? $"{(uint)(instrAddr >> 32):x8}`{unchecked((uint)instrAddr):x8} "
                : $"{instrAddr:x16} ";
        }
        return $"{unchecked((uint)instrAddr):x8} ";
    }

    private bool TryDisassembleRaw(ulong offset, out string line, out ulong endOffset)
    {
        if (_control is not null && _control.TryDisassemble(offset, 0, out string? dbgLine, out endOffset))
        {
            line = dbgLine;
            return true;
        }
        if (_lldbServices is not null && _lldbServices.TryDisassemble(offset, 0, out string? lldbLine, out endOffset))
        {
            line = lldbLine;
            return true;
        }

        line = string.Empty;
        endOffset = offset;
        return false;
    }

    private static void SkipToken(string text, ref int pos)
    {
        while (pos < text.Length && !IsTermSep(text[pos]))
        {
            pos++;
        }
        while (pos < text.Length && IsTermSep(text[pos]))
        {
            pos++;
        }
    }

    private static bool IsTermSep(char ch) => ch == '\0' || char.IsWhiteSpace(ch) || ch == ',';

    private static bool StartsWithAt(string text, int pos, string prefix) =>
        pos >= 0 && pos + prefix.Length <= text.Length &&
        text.AsSpan(pos, prefix.Length).Equals(prefix.AsSpan(), StringComparison.Ordinal);
}
