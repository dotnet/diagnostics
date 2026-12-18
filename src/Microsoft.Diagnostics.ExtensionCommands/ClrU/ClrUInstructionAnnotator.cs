// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal readonly record struct AnnotatedInstruction(DisassembledInstruction Instruction, string? Annotation = null);

internal abstract class ClrUInstructionAnnotator
{
    private static readonly SearchValues<char> s_hexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    protected ISOSDacInterface Dac { get; }
    protected IMemoryService Memory { get; }
    protected ITarget Target { get; }
    protected ClrUDisassembler Disassembler { get; }
    protected int PointerSize { get; }
    protected bool Is64Bit { get; }
    protected bool IsWindows { get; }

    protected ClrUInstructionAnnotator(
        ISOSDacInterface dac,
        IMemoryService memory,
        ITarget target,
        ClrUDisassembler disassembler)
    {
        Dac = dac;
        Memory = memory;
        Target = target;
        Disassembler = disassembler;
        PointerSize = memory.PointerSize;
        Is64Bit = PointerSize == 8;
        IsWindows = target.OperatingSystem == OSPlatform.Windows;
    }

    public static ClrUInstructionAnnotator Create(
        ISOSDacInterface dac,
        IMemoryService memory,
        ITarget target,
        ClrUDisassembler disassembler) =>
        target.Architecture switch
        {
            Architecture.X86 or Architecture.X64 => new X86X64InstructionAnnotator(dac, memory, target, disassembler),
            Architecture.Arm64 => new Arm64InstructionAnnotator(dac, memory, target, disassembler),
            Architecture.Arm => new ArmInstructionAnnotator(dac, memory, target, disassembler),
            Architecture.LoongArch64 => new LoongArch64InstructionAnnotator(dac, memory, target, disassembler),
            _ => new DefaultInstructionAnnotator(dac, memory, target, disassembler),
        };

    public abstract IEnumerable<AnnotatedInstruction> Annotate(IEnumerable<DisassembledInstruction> instructions);

    protected static AnnotatedInstruction CreateAnnotated(DisassembledInstruction inst, string? annotation = null)
    {
        if (inst.IsGcStress)
        {
            annotation = annotation is null ? " (gcstress)" : $" (gcstress){annotation}";
        }
        return new AnnotatedInstruction(inst, annotation);
    }

    private sealed class DefaultInstructionAnnotator(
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
                yield return CreateAnnotated(inst);
            }
        }
    }

    protected unsafe bool TryResolveMethodDescFromIP(ulong ip, out ClrDataAddress md)
    {
        ClrDataAddress dacIp = ToClrDataAddress(ip, PointerSize);
        ClrDataAddress localMd = 0;
        if (Dac.GetMethodDescPtrFromIP(dacIp, &localMd) == 0 && localMd != 0)
        {
            md = localMd;
            return true;
        }

        // Fall back to GetCodeHeaderData, which resolves StubPrecode/PInvoke/FCall/instantiating stubs
        // via NonVirtualEntry2MethodDesc (matching native IP2MethodDesc).
        DacpCodeHeaderData codeHeader = default;
        if (Dac.GetCodeHeaderData(dacIp, &codeHeader) == 0 && codeHeader.MethodDescPtr != 0)
        {
            md = codeHeader.MethodDescPtr;
            return true;
        }

        md = 0;
        return false;
    }

    protected unsafe string? FormatValue(ulong value, bool includeManagedCall, bool includeNativeSymbol)
    {
        if (value == 0)
        {
            return null;
        }

        ClrDataAddress dacVal = ToClrDataAddress(value, PointerSize);

        // MethodTable?
        DacpMethodTableData mtData = default;
        if (Dac.GetMethodTableData(dacVal, &mtData) == 0)
        {
            string mtName = Dac.GetMethodTableName(dacVal) ?? string.Empty;
            return $" (MT: {mtName})";
        }

        // Object (String or other managed object)?
        if (TryReadStringObject(dacVal, out string strContent))
        {
            return $" (\"{strContent}\")";
        }

        DacpObjectData objData = default;
        if (Dac.GetObjectData(dacVal, &objData) == 0 && objData.MethodTable != 0)
        {
            string objType = Dac.GetMethodTableName(objData.MethodTable) ?? string.Empty;
            if (!string.IsNullOrEmpty(objType))
            {
                return $" (Object: {objType})";
            }
        }

        // MethodDesc?
        DacpMethodDescData mdData = default;
        if (Dac.GetMethodDescData(dacVal, 0, &mdData, 0, null, null) == 0)
        {
            string mdName = Dac.GetMethodName(dacVal) ?? string.Empty;
            return $" (MD: {mdName})";
        }

        // JitHelper?
        string? helper = Dac.GetJitHelperFunctionName(dacVal);
        if (helper is not null)
        {
            return $" (JitHelp: {helper})";
        }

        if (includeManagedCall && TryResolveMethodDescFromIP(value, out ClrDataAddress md))
        {
            string mdName = Dac.GetMethodName(md) ?? string.Empty;
            return $" (code for MD: {mdName})";
        }

        if (includeNativeSymbol && Disassembler.TryGetNameByOffset(value, out string symbol))
        {
            return $" ({symbol})";
        }

        return null;
    }

    protected unsafe bool TryReadStringObject(ClrDataAddress dacAddr, out string content)
    {
        content = string.Empty;
        DacpUsefulGlobalsData globals = default;
        if (Dac.GetUsefulGlobals(&globals) != 0 || globals.StringMethodTable == 0)
        {
            return false;
        }
        DacpObjectData objData = default;
        if (Dac.GetObjectData(dacAddr, &objData) != 0 || objData.MethodTable != globals.StringMethodTable)
        {
            return false;
        }
        uint needed = 0;
        if (Dac.GetObjectStringData(dacAddr, 0, null, &needed) != 0 || needed == 0)
        {
            return false;
        }
        int length = (int)Math.Min(needed, 16384u);
        char[] buf = new char[length];
        fixed (char* pBuf = buf)
        {
            if (Dac.GetObjectStringData(dacAddr, (uint)buf.Length, pBuf, null) != 0)
            {
                return false;
            }
        }
        content = EscapeControlChars(ReadNullTerminatedString(buf));
        return true;
    }

    private static string EscapeControlChars(string value)
    {
        bool needsEscape = false;
        foreach (char c in value)
        {
            if (c < ' ')
            {
                needsEscape = true;
                break;
            }
        }
        if (!needsEscape)
        {
            return value;
        }

        StringBuilder sb = new(value.Length + 8);
        foreach (char c in value)
        {
            switch (c)
            {
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (c < ' ')
                    {
                        sb.Append($"\\x{(int)c:x2}");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.ToString();
    }

    protected bool GetValueFromExpr(string text, int pos, out ulong value)
    {
        value = 0;
        int cur = pos;
        bool byRef = IsByRef(text, ref cur);

        if (cur < text.Length && text[cur] == '#')
        {
            cur++;
        }

        bool negative = false;
        if (cur < text.Length && text[cur] == '-')
        {
            cur++;
            negative = true;
        }

        if (cur < text.Length && (StartsWithAt(text, cur, "0x") || char.IsAsciiHexDigit(text[cur])))
        {
            if (TryParseHexNumber(text, cur, out ulong parsed, out int endPos))
            {
                char endCh = endPos < text.Length ? text[endPos] : '\0';
                if ((!byRef && IsTermSep(endCh)) || (byRef && endCh == ']'))
                {
                    value = negative ? unchecked((ulong)(-(long)parsed)) : parsed;
                    if (byRef && Memory.ReadPointer(value, out ulong deref))
                    {
                        value = deref;
                    }
                    return true;
                }
            }
        }

        // Handle mscorlib+0xed310 (6e24d310)
        if (!byRef)
        {
            int p = cur;
            if (StartsWithAt(text, p, "offset "))
            {
                p += 7;
            }
            while (p < text.Length && text[p] != ' ' && text[p] != '+')
            {
                p++;
            }
            if (p < text.Length && text[p] == '+')
            {
                NextTerm(text, ref p);
                if (p < text.Length && text[p] == '(')
                {
                    p++;
                    if (TryParseHexNumber(text, p, out ulong parsed, out int endPos) &&
                        endPos < text.Length && text[endPos] == ')')
                    {
                        value = parsed;
                        return true;
                    }
                }
            }
        }
        else
        {
            // Handle dword/qword ptr [mscorlib+0x2bd788 (02ead788)], including symbol names that contain '('.
            int closeIdx = text.IndexOf(")]", cur, StringComparison.Ordinal);
            if (closeIdx > cur)
            {
                int openIdx = text.LastIndexOf('(', closeIdx - 1);
                if (openIdx >= cur &&
                    TryParseHexNumber(text, openIdx + 1, out ulong parsed, out int endPos) &&
                    endPos == closeIdx)
                {
                    value = parsed;
                    if (Memory.ReadPointer(value, out ulong deref))
                    {
                        value = deref;
                    }
                    return true;
                }
            }
        }

        if (Is64Bit && !byRef && StartsWithAt(text, cur, "CLRStub["))
        {
            int p = cur;
            while (p < text.Length && text[p] != '(')
            {
                p++;
            }
            if (p < text.Length && text[p] == '(')
            {
                p++;
                if (TryParseHexNumber(text, p, out ulong parsed, out int endPos) &&
                    endPos < text.Length && text[endPos] == ')')
                {
                    value = parsed;
                    return true;
                }
            }
        }

        return false;
    }

    protected virtual bool IsByRef(string text, ref int pos)
    {
        if (pos < text.Length && text[pos] == '[')
        {
            pos++;
            return true;
        }
        return false;
    }

    protected void NextTerm(string text, ref int pos)
    {
        if (IsByRef(text, ref pos))
        {
            while (pos < text.Length && text[pos] != ']')
            {
                pos++;
            }
            if (pos < text.Length && text[pos] == ']')
            {
                pos++;
            }
        }

        while (pos < text.Length && !IsTermSep(text[pos]))
        {
            pos++;
        }

        while (pos < text.Length && IsTermSep(text[pos]))
        {
            pos++;
        }
    }

    protected bool TryParseHexNumber(string text, int pos, out ulong value, out int endPos)
    {
        value = 0;
        endPos = pos;
        ReadOnlySpan<char> span = text.AsSpan(pos);
        int cur = pos;
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            cur += 2;
            span = span[2..];
        }

        int len1 = span.IndexOfAnyExcept(s_hexDigits);
        if (len1 < 0)
        {
            len1 = span.Length;
        }
        if (len1 == 0 || !ulong.TryParse(span[..len1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        cur += len1;
        span = span[len1..];

        if (Is64Bit && span.Length >= 2 && span[0] == '`' && char.IsAsciiHexDigit(span[1]))
        {
            span = span[1..];
            int len2 = span.IndexOfAnyExcept(s_hexDigits);
            if (len2 < 0)
            {
                len2 = span.Length;
            }
            if (!ulong.TryParse(span[..len2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong lo))
            {
                return false;
            }
            value = (value << 32) | lo;
            cur += 1 + len2;
            span = span[len2..];
        }

        if (span.Length > 0 && (span[0] == 'h' || span[0] == 'H'))
        {
            cur++;
        }

        endPos = cur;
        return true;
    }

    protected static bool IsTermSep(char ch) => ch == '\0' || char.IsWhiteSpace(ch) || ch == ',';

    protected static bool StartsWithAt(string text, int pos, string prefix) =>
        (uint)pos <= (uint)text.Length &&
        text.AsSpan(pos).StartsWith(prefix, StringComparison.Ordinal);
}
