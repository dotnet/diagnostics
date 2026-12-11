// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class LoongArch64InstructionAnnotator(
    ISOSDacInterface dac,
    IMemoryService memory,
    ITarget target,
    ClrUDisassembler disassembler)
    : ClrUInstructionAnnotator(dac, memory, target, disassembler)
{
    public override IEnumerable<AnnotatedInstruction> Annotate(IEnumerable<DisassembledInstruction> instructions)
    {
        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // Matching native disasmLOONGARCH64.cpp: operands are base-10 PC-relative byte offsets.
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw bytes

            string? annotation = null;
            if (StartsWithAt(line, pos, "beq ") || StartsWithAt(line, pos, "bne ") ||
                StartsWithAt(line, pos, "blt ") || StartsWithAt(line, pos, "bge ") ||
                StartsWithAt(line, pos, "bltu ") || StartsWithAt(line, pos, "bgeu "))
            {
                NextTerm(line, ref pos);
                NextTerm(line, ref pos);
                NextTerm(line, ref pos);
                if (TryParseSignedDecimal(line, pos, out long delta))
                {
                    ulong targetAddr = unchecked(inst.Address + (ulong)delta);
                    annotation = $"(0x{targetAddr:x})";
                }
            }
            else if (StartsWithAt(line, pos, "beqz ") || StartsWithAt(line, pos, "bnez ") ||
                     StartsWithAt(line, pos, "bceqz ") || StartsWithAt(line, pos, "bcnez "))
            {
                NextTerm(line, ref pos);
                NextTerm(line, ref pos);
                if (TryParseSignedDecimal(line, pos, out long delta))
                {
                    ulong targetAddr = unchecked(inst.Address + (ulong)delta);
                    annotation = $"(0x{targetAddr:x})";
                }
            }
            else if (StartsWithAt(line, pos, "b ") || StartsWithAt(line, pos, "bl "))
            {
                NextTerm(line, ref pos);
                if (TryParseSignedDecimal(line, pos, out long delta))
                {
                    ulong targetAddr = unchecked(inst.Address + (ulong)delta);
                    string? symbol = FormatValue(targetAddr, includeManagedCall: true, includeNativeSymbol: true);
                    annotation = symbol is not null ? $"(0x{targetAddr:x}){symbol}" : $"(0x{targetAddr:x})";
                }
            }

            yield return CreateAnnotated(inst, annotation);
        }
    }

    private static bool TryParseSignedDecimal(string text, int pos, out long value)
    {
        int start = pos;
        if (pos < text.Length && (text[pos] == '-' || text[pos] == '+'))
        {
            pos++;
        }
        int digitStart = pos;
        while (pos < text.Length && char.IsAsciiDigit(text[pos]))
        {
            pos++;
        }
        if (pos == digitStart)
        {
            value = 0;
            return false;
        }
        return long.TryParse(text.AsSpan(start, pos - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }
}
