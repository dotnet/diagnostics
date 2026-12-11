// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class Arm64InstructionAnnotator(
    ISOSDacInterface dac,
    IMemoryService memory,
    ITarget target,
    ClrUDisassembler disassembler)
    : ClrUInstructionAnnotator(dac, memory, target, disassembler)
{
    public override IEnumerable<AnnotatedInstruction> Annotate(IEnumerable<DisassembledInstruction> instructions)
    {
        ulong accumulatedConstant = 0;
        bool loBitsSet = false;
        bool hiBitsSet = false;
        DisassembledInstruction? pending = null;

        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // e.g. "00007ff8`12340000 d28acf00 mov x0, #0x5678"
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw instruction bytes

            if (pending is DisassembledInstruction prev)
            {
                // Flush the buffered movk; annotate it if the mov/movk sequence just ended
                string? pendingAnnotation = null;
                if (loBitsSet && hiBitsSet && !StartsWithAt(line, pos, "movk "))
                {
                    pendingAnnotation = FormatValue(accumulatedConstant, includeManagedCall: false, includeNativeSymbol: true);
                    accumulatedConstant = 0;
                }
                yield return CreateAnnotated(prev, pendingAnnotation);
                pending = null;
            }

            if (StartsWithAt(line, pos, "mov "))
            {
                int hashIdx = line.IndexOf('#', pos);
                if (hashIdx >= 0 && GetValueFromExpr(line, hashIdx, out ulong val))
                {
                    accumulatedConstant = val;
                    loBitsSet = true;
                }
                yield return CreateAnnotated(inst);
            }
            else if (StartsWithAt(line, pos, "movk "))
            {
                int firstHash = line.IndexOf('#', pos);
                int lastHash = line.LastIndexOf('#');
                if (firstHash >= 0 && lastHash > firstHash && accumulatedConstant > 0 &&
                    TryParseShiftAmount(line, lastHash + 1, out int shiftAmount) &&
                    GetValueFromExpr(line, firstHash, out ulong constant))
                {
                    accumulatedConstant = unchecked(accumulatedConstant + (constant << shiftAmount));
                    hiBitsSet = true;
                }
                pending = inst;
            }
            else
            {
                accumulatedConstant = 0;
                loBitsSet = false;
                hiBitsSet = false;
                string? annotation = null;
                int eqIdx = line.IndexOf('=', pos);
                if (eqIdx >= 0 && GetValueFromExpr(line, eqIdx + 1, out ulong val))
                {
                    annotation = FormatValue(val, includeManagedCall: false, includeNativeSymbol: true);
                }
                yield return CreateAnnotated(inst, annotation);
            }
        }

        if (pending is DisassembledInstruction last)
        {
            string? lastAnnotation = loBitsSet && hiBitsSet
                ? FormatValue(accumulatedConstant, includeManagedCall: false, includeNativeSymbol: true)
                : null;
            yield return CreateAnnotated(last, lastAnnotation);
        }
    }

    private static bool TryParseShiftAmount(string text, int pos, out int shift)
    {
        System.ReadOnlySpan<char> span = text.AsSpan(pos);
        bool isHex = span.StartsWith("0x", System.StringComparison.OrdinalIgnoreCase);
        if (isHex)
        {
            span = span[2..];
        }
        int len = 0;
        while (len < span.Length && (isHex ? char.IsAsciiHexDigit(span[len]) : char.IsAsciiDigit(span[len])))
        {
            len++;
        }
        if (len == 0)
        {
            shift = 0;
            return false;
        }
        System.Globalization.NumberStyles style = isHex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.None;
        return int.TryParse(span[..len], style, System.Globalization.CultureInfo.InvariantCulture, out shift);
    }
}
