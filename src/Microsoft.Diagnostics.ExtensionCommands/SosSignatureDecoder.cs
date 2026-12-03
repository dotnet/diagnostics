// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class SosSignatureDecoder
{
    private const int MaxDepth = 64;
    private const int MaxBytes = 64 * 1024;
    private static readonly string[] s_callingConventions =
    [
        "[DEFAULT]", "[C]", "[STDCALL]", "[THISCALL]", "[FASTCALL]", "[VARARG]",
        "[FIELD]", "[LOCALSIG]", "[PROPERTY]", "[UNMANAGED]", "[GENERICINST]", "[NATIVEVARARG]",
    ];

    private readonly Func<byte> _readByte;
    private readonly int _pointerSize;
    private readonly Func<uint, string?>? _resolveTypeToken;
    private readonly Func<ulong, string?>? _resolveMethodTable;
    private readonly StringBuilder _text = new();

    private SosSignatureDecoder(
        Func<byte> readByte,
        int pointerSize,
        Func<uint, string?>? resolveTypeToken,
        Func<ulong, string?>? resolveMethodTable)
    {
        _readByte = readByte;
        _pointerSize = pointerSize;
        _resolveTypeToken = resolveTypeToken;
        _resolveMethodTable = resolveMethodTable;
    }

    public static SosSignatureDecoder FromMemory(
        IMemoryService memory,
        ulong address,
        Func<uint, string?>? resolveTypeToken,
        Func<ulong, string?>? resolveMethodTable,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[256];
        int position = 0;
        int bufferOffset = 0;
        int bufferLength = 0;

        byte ReadFromMemory()
        {
            if (position == bufferOffset + bufferLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (position == MaxBytes || address > ulong.MaxValue - (uint)position)
                {
                    throw new DiagnosticsException("Invalid signature: signature exceeds the supported read limit.");
                }
                bufferOffset = position;
                int length = Math.Min(buffer.Length, MaxBytes - position);
                Span<byte> slice = buffer.AsSpan(0, length);
                ulong readAddress = address + (uint)position;
                memory.ReadMemory(readAddress, slice, out bufferLength);
                if (bufferLength == 0)
                {
                    // Some debugger readers don't return partial data across an unreadable page.
                    memory.ReadMemory(readAddress, slice[..1], out bufferLength);
                    if (bufferLength == 0)
                    {
                        throw new DiagnosticsException($"Invalid signature: unable to read memory at {readAddress:x}.");
                    }
                }
            }
            return buffer[position++ - bufferOffset];
        }

        return new SosSignatureDecoder(ReadFromMemory, memory.PointerSize, resolveTypeToken, resolveMethodTable);
    }

    public static SosSignatureDecoder FromBytes(
        byte[] bytes,
        int pointerSize,
        Func<uint, string?>? resolveTypeToken,
        Func<ulong, string?>? resolveMethodTable,
        CancellationToken cancellationToken)
    {
        int position = 0;

        byte ReadFromBytes()
        {
            if (position >= bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new DiagnosticsException("Invalid signature: unexpected end of signature blob.");
            }
            return bytes[position++];
        }

        return new SosSignatureDecoder(ReadFromBytes, pointerSize, resolveTypeToken, resolveMethodTable);
    }

    public string ReadElement()
    {
        AppendType(0);
        return _text.ToString();
    }

    public string ReadSignature(string? memberName = null)
    {
        AppendSignature(0, functionPointer: false, memberName);
        return _text.ToString();
    }

    private void AppendSignature(int depth, bool functionPointer, string? memberName = null)
    {
        const int Generic = 0x10;
        const int HasThis = 0x20;
        const int ExplicitThis = 0x40;
        const int Field = 6;
        const int Locals = 7;

        int header = ReadCompressed();
        int convention = header & 0xF;
        string label = convention < s_callingConventions.Length ? s_callingConventions[convention] : "[UNKNOWN]";
        if (functionPointer)
        {
            if ((header & ExplicitThis) != 0)
            {
                _text.Append("[explicit] ");
            }
            if ((header & HasThis) != 0)
            {
                _text.Append("[hasThis] ");
            }
            _text.Append(label);
        }
        else
        {
            _text.Append(label).Append(' ');
            if (convention == Field)
            {
                AppendType(depth);
                _text.Append(' ');
                if (!string.IsNullOrEmpty(memberName))
                {
                    _text.Append(memberName);
                }
                return;
            }
            if ((header & HasThis) != 0)
            {
                _text.Append("[hasThis] ");
            }
            if ((header & ExplicitThis) != 0)
            {
                _text.Append("[explicit] ");
            }
        }

        if ((header & Generic) != 0)
        {
            _text.Append("[generic:").Append(ReadCompressed()).Append("] ");
        }
        int count = ReadCompressed();
        if (functionPointer || convention != Locals)
        {
            AppendType(depth);
            if (functionPointer)
            {
                _text.Append('(');
            }
            else if (!string.IsNullOrEmpty(memberName))
            {
                _text.Append(' ').Append(memberName).Append('(');
            }
            else
            {
                _text.Append(" (");
            }
        }
        AppendTypes(count, depth);
        _text.Append(')');
    }

    private void AppendTypes(int count, int depth)
    {
        for (int i = 0; i < count; i++)
        {
            if (i != 0)
            {
                _text.Append(',');
            }
            AppendType(depth);
        }
    }

    private void AppendType(int depth)
    {
        if (depth >= MaxDepth)
        {
            throw new DiagnosticsException("Invalid signature: type nesting exceeds the supported limit.");
        }
        int code = ReadCompressed();
        string? primitive = code switch
        {
            0x00 => "End",
            0x01 => "Void",
            0x02 => "Boolean",
            0x03 => "Char",
            0x04 => "I1",
            0x05 => "U1",
            0x06 => "I2",
            0x07 => "U2",
            0x08 => "I4",
            0x09 => "U4",
            0x0A => "I8",
            0x0B => "U8",
            0x0C => "R4",
            0x0D => "R8",
            0x0E => "String",
            0x16 => "TypedByRef",
            0x18 => "IntPtr",
            0x19 => "UIntPtr",
            0x1C => "Object",
            _ => null,
        };
        if (primitive is not null)
        {
            _text.Append(primitive);
            return;
        }

        switch (code)
        {
            case 0x0F:
            case 0x10:
            case 0x1D:
            case 0x41:
            case 0x45:
                _text.Append(code switch
                {
                    0x0F => "Ptr ",
                    0x10 => "ByRef ",
                    0x1D => "SZArray ",
                    0x41 => "<ELEMENT_TYPE_SENTINEL> ",
                    _ => "PINNED ",
                });
                AppendType(depth + 1);
                break;
            case 0x11:
            case 0x12:
            case 0x1F:
            case 0x20:
                _text.Append(code switch
                {
                    0x11 => "ValueType ",
                    0x12 => "Class ",
                    0x1F => "CMOD_REQD ",
                    _ => "CMOD_OPT ",
                }).Append(ReadTypeName());
                if (code is 0x1F or 0x20)
                {
                    _text.Append(' ');
                    AppendType(depth + 1);
                }
                break;
            case 0x13:
            case 0x1E:
                _text.Append(code == 0x13 ? "!" : "!!").Append(ReadCompressed());
                break;
            case 0x14:
                _text.Append("MDArray {");
                AppendType(depth + 1);
                AppendArrayShape();
                break;
            case 0x15:
                AppendType(depth + 1);
                int count = ReadCompressed();
                _text.Append('<');
                AppendTypes(count, depth + 1);
                _text.Append('>');
                break;
            case 0x1B:
                _text.Append("FnPtr ");
                AppendSignature(depth + 1, functionPointer: true);
                break;
            case 0x21:
                ulong methodTable = 0;
                for (int i = 0; i < _pointerSize; i++)
                {
                    methodTable |= (ulong)ReadByte() << (8 * i);
                }
                string? name = _resolveMethodTable?.Invoke(methodTable);
                if (name is null)
                {
                    throw new DiagnosticsException($"Unable to resolve signature method table {methodTable:x}.");
                }
                _text.Append($"INTERNAL MT {methodTable:x} ").Append(name);
                break;
            default:
                throw new DiagnosticsException($"Invalid signature: unrecognized element type 0x{code:x}.");
        }
    }

    private void AppendArrayShape()
    {
        int rank = ReadCompressed();
        _text.Append(", ").Append(rank);
        if (rank == 0)
        {
            return;
        }

        int sizes = ReadCompressed();
        _text.Append(' ').Append(sizes);
        if (sizes == 0)
        {
            _text.Append(' ');
        }
        for (int i = 0; i < sizes; i++)
        {
            _text.Append(ReadCompressed()).Append(' ');
        }
        int bounds = ReadCompressed();
        _text.Append(bounds).Append(' ');
        for (int i = 0; i < bounds; i++)
        {
            _text.Append(ReadCompressed(signed: true)).Append(' ');
        }
        _text.Append('}');
    }

    private string ReadTypeName()
    {
        int encoded = ReadCompressed();
        uint rid = (uint)encoded >> 2;
        uint tag = (uint)encoded & 3;
        if (rid > 0xFFFFFF || tag == 3)
        {
            throw new DiagnosticsException("Invalid signature: invalid type token.");
        }
        if (tag == 2)
        {
            return $"{0x1B000000 | rid:x}";
        }
        uint token = (tag == 0 ? 0x02000000u : 0x01000000u) | rid;
        if (rid == 0)
        {
            return "";
        }
        return _resolveTypeToken?.Invoke(token) ?? $"0x{token:x8}";
    }

    private int ReadCompressed(bool signed = false)
    {
        int first = ReadByte();
        int bits = 7;
        int value = first;
        if ((first & 0xC0) == 0x80)
        {
            bits = 14;
            value = ((first & 0x3F) << 8) | ReadByte();
        }
        else if ((first & 0xE0) == 0xC0)
        {
            bits = 29;
            value = ((first & 0x1F) << 24) | (ReadByte() << 16) | (ReadByte() << 8) | ReadByte();
        }
        else if ((first & 0x80) != 0)
        {
            throw new DiagnosticsException("Invalid signature: invalid compressed integer.");
        }
        return signed ? (value >> 1) | ((value & 1) == 0 ? 0 : -1 << (bits - 1)) : value;
    }

    private byte ReadByte() => _readByte();
}
