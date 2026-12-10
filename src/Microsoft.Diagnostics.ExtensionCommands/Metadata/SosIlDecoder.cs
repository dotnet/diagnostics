// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal static class SosIlDecoder
    {
        private static readonly Dictionary<ushort, OpCode> s_opCodes = CreateOpCodeTable();

        internal readonly record struct Header(int Size, int CodeSize, bool HasSections)
        {
            internal static Header Read(ReadOnlySpan<byte> bytes)
            {
                if (!bytes.IsEmpty)
                {
                    switch (bytes[0] & 3)
                    {
                        case 2:
                            return new Header(1, bytes[0] >> 2, false);
                        case 3 when bytes.Length >= 12:
                            int flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
                            int size = (flags >> 12) * 4;
                            int codeSize = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
                            if (size >= 12 && codeSize >= 0)
                            {
                                return new Header(size, codeSize, (flags & 8) != 0);
                            }
                            break;
                    }
                }

                throw new DiagnosticsException("Invalid or truncated IL method header.");
            }
        }

        internal readonly record struct ExceptionRegion(int TryStart, int TryEnd, int HandlerStart, int HandlerEnd, bool IsFinally);

        internal readonly record struct Section(int Size, bool IsFat, bool IsExceptionTable, bool HasMoreSections)
        {
            internal static Section Read(ReadOnlySpan<byte> bytes)
            {
                if (bytes.Length < 4)
                {
                    throw new DiagnosticsException("Truncated IL method section header.");
                }

                bool fat = (bytes[0] & 0x40) != 0;
                int size = fat ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(bytes) >> 8) : bytes[1];
                if (size < 4)
                {
                    throw new DiagnosticsException("Invalid IL method section size.");
                }
                return new Section(size, fat, (bytes[0] & 0x3f) == 1, (bytes[0] & 0x80) != 0);
            }

            internal void ReadRegions(ReadOnlySpan<byte> section, int codeSize, List<ExceptionRegion> regions)
            {
                if (!IsExceptionTable)
                {
                    return;
                }

                int clauseSize = IsFat ? 24 : 12;
                if (section.Length < Size || (Size - 4) % clauseSize != 0)
                {
                    throw new DiagnosticsException("Invalid or truncated IL exception table.");
                }

                for (int position = 4; position < Size; position += clauseSize)
                {
                    ReadOnlySpan<byte> clause = section.Slice(position, clauseSize);
                    uint flags = IsFat ? BinaryPrimitives.ReadUInt32LittleEndian(clause) : BinaryPrimitives.ReadUInt16LittleEndian(clause);
                    uint tryStart = IsFat ? BinaryPrimitives.ReadUInt32LittleEndian(clause[4..]) : BinaryPrimitives.ReadUInt16LittleEndian(clause[2..]);
                    uint trySize = IsFat ? BinaryPrimitives.ReadUInt32LittleEndian(clause[8..]) : clause[4];
                    uint handlerStart = IsFat ? BinaryPrimitives.ReadUInt32LittleEndian(clause[12..]) : BinaryPrimitives.ReadUInt16LittleEndian(clause[5..]);
                    uint handlerSize = IsFat ? BinaryPrimitives.ReadUInt32LittleEndian(clause[16..]) : clause[7];
                    if ((ulong)tryStart + trySize > (uint)codeSize || (ulong)handlerStart + handlerSize > (uint)codeSize ||
                        trySize == 0 || handlerSize == 0)
                    {
                        throw new DiagnosticsException("IL exception region extends outside the method body or is empty.");
                    }
                    regions.Add(new ExceptionRegion((int)tryStart, (int)(tryStart + trySize),
                        (int)handlerStart, (int)(handlerStart + handlerSize), flags == 2));
                }
            }
        }

        internal static void Decode(ReadOnlySpan<byte> code, Func<uint, string?>? resolveToken, IReadOnlyList<ExceptionRegion> regions, Action<string> writeLine, CancellationToken cancellationToken)
        {
            Dictionary<int, List<(string Name, bool Start)>> boundaries = new();
            foreach (ExceptionRegion region in regions)
            {
                AddBoundary(region.TryStart, ".try", true);
                AddBoundary(region.TryEnd, ".try", false);
                string handler = region.IsFinally ? ".finally" : ".catch";
                AddBoundary(region.HandlerStart, handler, true);
                AddBoundary(region.HandlerEnd, handler, false);
            }

            Reader reader = new(code);
            int indent = 0;
            StringBuilder line = new();
            while (reader.Position < code.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int offset = reader.Position;
                ushort value = reader.ReadByte();
                if (value == 0xfe)
                {
                    value = (ushort)(0xfe00 | reader.ReadByte());
                }
                if (!s_opCodes.TryGetValue(value, out OpCode opCode))
                {
                    throw new DiagnosticsException($"Unknown IL opcode 0x{value:x} at IL_{offset:x4}.");
                }

                EmitBoundaries(offset);

                line.Clear();
                line.Append(' ', indent).Append(CultureInfo.InvariantCulture, $"IL_{offset:x4}: {opCode.Name} ");
                switch (opCode.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineVar:
                        line.Append(CultureInfo.InvariantCulture, $"VAR OR ARG {reader.ReadByte()}");
                        break;
                    case OperandType.InlineVar:
                        line.Append(CultureInfo.InvariantCulture, $"VAR OR ARG {BinaryPrimitives.ReadUInt16LittleEndian(reader.Read(2))}");
                        break;
                    case OperandType.ShortInlineI:
                        byte immediate = reader.ReadByte();
                        line.Append(CultureInfo.InvariantCulture, $"{(opCode == OpCodes.Ldc_I4_S ? unchecked((sbyte)immediate) : immediate)}");
                        break;
                    case OperandType.InlineI:
                        line.Append(CultureInfo.InvariantCulture, $"{reader.ReadInt32()}");
                        break;
                    case OperandType.InlineI8:
                        line.Append(CultureInfo.InvariantCulture, $"{BinaryPrimitives.ReadInt64LittleEndian(reader.Read(8))}");
                        break;
                    case OperandType.ShortInlineR:
                        line.Append(CultureInfo.InvariantCulture, $"{BinaryPrimitives.ReadSingleLittleEndian(reader.Read(4)):F6}");
                        break;
                    case OperandType.InlineR:
                        line.Append(CultureInfo.InvariantCulture, $"{BinaryPrimitives.ReadDoubleLittleEndian(reader.Read(8)):F6}");
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.InlineBrTarget:
                        int displacement = opCode.OperandType == OperandType.ShortInlineBrTarget ? unchecked((sbyte)reader.ReadByte()) : reader.ReadInt32();
                        line.Append(CultureInfo.InvariantCulture, $"IL_{(long)reader.Position + displacement:x4}");
                        break;
                    case OperandType.InlineSwitch:
                        int count = reader.ReadInt32();
                        if (count < 0 || count > (code.Length - reader.Position) / sizeof(int))
                        {
                            throw new DiagnosticsException($"Invalid IL switch table at IL_{offset:x4}.");
                        }
                        int endOfTable = reader.Position + count * sizeof(int);
                        line.Append('(');
                        for (int i = 0; i < count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (i != 0)
                            {
                                line.Append(", ");
                            }
                            line.Append(CultureInfo.InvariantCulture, $"IL_{(long)endOfTable + reader.ReadInt32():x4}");
                        }
                        line.Append(')');
                        break;
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineSig:
                    case OperandType.InlineString:
                    case OperandType.InlineTok:
                    case OperandType.InlineType:
                        uint token = unchecked((uint)reader.ReadInt32());
                        line.Append(resolveToken?.Invoke(token) ?? $"TOKEN {token:x}");
                        break;
                    default:
                        throw new DiagnosticsException($"Unsupported IL operand kind {opCode.OperandType} at IL_{offset:x4}.");
                }
                writeLine(line.ToString());
            }

            EmitBoundaries(code.Length);

            void EmitBoundaries(int position)
            {
                if (boundaries.TryGetValue(position, out List<(string Name, bool Start)>? events))
                {
                    foreach ((string name, bool start) in events)
                    {
                        if (start)
                        {
                            string padding = new(' ', indent);
                            writeLine(padding + name);
                            writeLine(padding + "{");
                            indent += 2;
                        }
                        else
                        {
                            indent = Math.Max(0, indent - 2);
                            writeLine(new string(' ', indent) + "} // end " + name);
                        }
                    }
                }
            }

            void AddBoundary(int position, string name, bool start)
            {
                if (!boundaries.TryGetValue(position, out List<(string, bool)>? events))
                {
                    boundaries.Add(position, events = new());
                }
                events.Add((name, start));
            }
        }

        private static Dictionary<ushort, OpCode> CreateOpCodeTable()
        {
            Dictionary<ushort, OpCode> opCodes = new();
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.GetValue(null) is OpCode opCode && opCode.OpCodeType != OpCodeType.Nternal)
                {
                    opCodes.Add(unchecked((ushort)opCode.Value), opCode);
                }
            }
            return opCodes;
        }

        private ref struct Reader
        {
            private readonly ReadOnlySpan<byte> _code;

            internal Reader(ReadOnlySpan<byte> code) => _code = code;

            internal int Position { get; private set; }

            internal ReadOnlySpan<byte> Read(int size)
            {
                if (size > _code.Length - Position)
                {
                    throw new DiagnosticsException($"Truncated IL at IL_{Position:x4}.");
                }
                ReadOnlySpan<byte> bytes = _code.Slice(Position, size);
                Position += size;
                return bytes;
            }

            internal byte ReadByte() => Read(1)[0];

            internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Read(4));
        }
    }
}
