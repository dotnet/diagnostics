// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Collections.Generic;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class ArmInstructionAnnotator(
    ISOSDacInterface dac,
    IMemoryService memory,
    ITarget target,
    ClrUDisassembler disassembler)
    : ClrUInstructionAnnotator(dac, memory, target, disassembler)
{
    public override IEnumerable<AnnotatedInstruction> Annotate(IEnumerable<DisassembledInstruction> instructions)
    {
        bool lastWasMovW = false;
        ulong lowBits = 0;

        foreach (DisassembledInstruction inst in instructions)
        {
            // Disassembly lines have the form: "<addr> <bytes> <mnemonic> <operands>"
            // e.g. "00a12340 f2456078 movw r0, #0x5678"
            string line = inst.Text;
            int pos = 0;
            NextTerm(line, ref pos); // skip address
            NextTerm(line, ref pos); // skip raw instruction bytes

            string? annotation = null;
            if (StartsWithAt(line, pos, "movw ") || StartsWithAt(line, pos, "mov "))
            {
                int hashIdx = line.IndexOf('#', pos);
                if (hashIdx >= 0 && GetValueFromExpr(line, hashIdx, out ulong val))
                {
                    lowBits = val;
                    lastWasMovW = true;
                }
            }
            else
            {
                if (StartsWithAt(line, pos, "movt ") && lastWasMovW)
                {
                    int hashIdx = line.IndexOf('#', pos);
                    if (hashIdx >= 0 && GetValueFromExpr(line, hashIdx, out ulong highBits))
                    {
                        annotation = FormatArmValue((highBits << 16) | lowBits);
                    }
                }
                else
                {
                    int eqIdx = line.IndexOf('=', pos);
                    if (eqIdx >= 0 && GetValueFromExpr(line, eqIdx + 1, out ulong val))
                    {
                        annotation = FormatArmValue(val);
                    }
                }
                lastWasMovW = false;
            }

            yield return CreateAnnotated(inst, annotation);
        }
    }

    private string? FormatArmValue(ulong value) =>
        value == 0
            ? null
            : FormatValue(IsWindows ? (value & ~1UL) : (value | 1UL), includeManagedCall: true, includeNativeSymbol: true);
}
