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
        internal const int MaxBodySize = 64 * 1024 * 1024;

        private const byte HeaderFormatMask = 0x3;
        private const byte TinyHeaderFormat = 0x2;
        private const byte FatHeaderFormat = 0x3;
        private const ushort HeaderMoreSects = 0x8;
        private const int TinyHeaderSize = 1;
        private const int FatHeaderSize = 12;

        private const byte SectionKindMask = 0x3f;
        private const byte SectionEHTable = 0x1;
        private const byte SectionFatFormat = 0x40;
        private const byte SectionMoreSects = 0x80;
        private const int SectionHeaderSize = 4;
        private const uint EHClauseFinally = 0x2;
        private const int SmallEHClauseSize = 12;
        private const int FatEHClauseSize = 24;

        private static readonly Dictionary<ushort, OpCode> s_opCodes = CreateOpCodeTable();

        internal readonly record struct ExceptionRegion(int TryStart, int TryEnd, int HandlerStart, int HandlerEnd, bool IsFinally);

        internal readonly record struct MethodBody(byte[] Code, IReadOnlyList<ExceptionRegion> Regions);

        internal static MethodBody ReadMethodBody(IMemoryService memory, ulong address, CancellationToken cancellationToken)
        {
            Header header = Header.Read(memory, address);
            int bodySize = header.CodeSize;
            if (bodySize > MaxBodySize - header.Size)
            {
                throw new DiagnosticsException("IL method body exceeds the supported size.");
            }

            ulong codeAddress = AddOffset(address, header.Size);
            byte[] code = new byte[bodySize];
            ReadExact(memory, codeAddress, code);

            List<ExceptionRegion> regions = [];
            if (header.HasSections)
            {
                ulong endOfCode = AddOffset(codeAddress, bodySize);
                ulong sectionAddress = AddOffset(endOfCode, (int)((4 - (endOfCode & 3)) & 3));
                Span<byte> sectionHeader = stackalloc byte[SectionHeaderSize];
                Section section;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReadExact(memory, sectionAddress, sectionHeader);
                    section = Section.Read(sectionHeader);
                    if (sectionAddress - address + (uint)section.Size > MaxBodySize)
                    {
                        throw new DiagnosticsException("IL method sections exceed the supported size.");
                    }
                    if (section.IsExceptionTable)
                    {
                        byte[] bytes = new byte[section.Size];
                        ReadExact(memory, sectionAddress, bytes);
                        section.ReadRegions(bytes, code.Length, regions);
                    }
                    sectionAddress = AddOffset(sectionAddress, (section.Size + 3) & ~3);
                }
                while (section.HasMoreSections);
            }

            return new MethodBody(code, regions);
        }

        private static void ReadExact(IMemoryService memory, ulong address, Span<byte> bytes)
        {
            if (!bytes.IsEmpty && (!memory.ReadMemory(address, bytes, out int read) || read != bytes.Length))
            {
                throw new DiagnosticsException($"Failed to read IL memory at 0x{address:x}.");
            }
        }

        private static ulong AddOffset(ulong address, long offset) =>
            (ulong)offset <= ulong.MaxValue - address ? address + (ulong)offset : throw new DiagnosticsException("IL address overflow.");

        private readonly record struct Header(int Size, int CodeSize, bool HasSections)
        {
            internal static Header Read(IMemoryService memory, ulong address)
            {
                Span<byte> bytes = stackalloc byte[FatHeaderSize];
                ReadExact(memory, address, bytes[..TinyHeaderSize]);
                if ((bytes[0] & HeaderFormatMask) == FatHeaderFormat)
                {
                    ReadExact(memory, address, bytes);
                    return Read(bytes);
                }
                return Read(bytes[..TinyHeaderSize]);
            }

            internal static Header Read(ReadOnlySpan<byte> bytes)
            {
                if (!bytes.IsEmpty)
                {
                    switch (bytes[0] & HeaderFormatMask)
                    {
                        case TinyHeaderFormat:
                            return new Header(TinyHeaderSize, bytes[0] >> 2, false);
                        case FatHeaderFormat when bytes.Length >= FatHeaderSize:
                            int flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
                            int size = (flags >> 12) * 4;
                            int codeSize = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
                            if (size >= FatHeaderSize && codeSize >= 0)
                            {
                                return new Header(size, codeSize, (flags & HeaderMoreSects) != 0);
                            }
                            break;
                    }
                }

                throw new DiagnosticsException("Invalid or truncated IL method header.");
            }
        }

        private readonly record struct Section(int Size, bool IsFat, bool IsExceptionTable, bool HasMoreSections)
        {
            internal static Section Read(ReadOnlySpan<byte> bytes)
            {
                if (bytes.Length < SectionHeaderSize)
                {
                    throw new DiagnosticsException("Truncated IL method section header.");
                }

                bool fat = (bytes[0] & SectionFatFormat) != 0;
                int size = fat ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(bytes) >> 8) : bytes[1];
                if (size < SectionHeaderSize)
                {
                    throw new DiagnosticsException("Invalid IL method section size.");
                }
                return new Section(size, fat, (bytes[0] & SectionKindMask) == SectionEHTable, (bytes[0] & SectionMoreSects) != 0);
            }

            internal void ReadRegions(ReadOnlySpan<byte> section, int codeSize, List<ExceptionRegion> regions)
            {
                if (!IsExceptionTable)
                {
                    return;
                }

                int clauseSize = IsFat ? FatEHClauseSize : SmallEHClauseSize;
                if (section.Length < Size || (Size - SectionHeaderSize) % clauseSize != 0)
                {
                    throw new DiagnosticsException("Invalid or truncated IL exception table.");
                }

                for (int position = SectionHeaderSize; position < Size; position += clauseSize)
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
                        (int)handlerStart, (int)(handlerStart + handlerSize), flags == EHClauseFinally));
                }
            }
        }

        internal readonly record struct DecodedLine(int Offset, string Text);

        internal static IEnumerable<DecodedLine> Decode(
            ReadOnlyMemory<byte> code,
            Func<uint, string?>? resolveToken,
            IReadOnlyList<ExceptionRegion> regions,
            CancellationToken cancellationToken)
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

                if (boundaries.TryGetValue(offset, out List<(string Name, bool Start)>? events))
                {
                    foreach ((string name, bool start) in events)
                    {
                        if (start)
                        {
                            string padding = new(' ', indent);
                            yield return new DecodedLine(offset, padding + name);
                            yield return new DecodedLine(offset, padding + "{");
                            indent += 2;
                        }
                        else
                        {
                            indent = Math.Max(0, indent - 2);
                            yield return new DecodedLine(offset, new string(' ', indent) + "} // end " + name);
                        }
                    }
                }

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
                yield return new DecodedLine(offset, line.ToString());
            }

            if (boundaries.TryGetValue(code.Length, out List<(string Name, bool Start)>? endEvents))
            {
                foreach ((string name, bool start) in endEvents)
                {
                    if (start)
                    {
                        string padding = new(' ', indent);
                        yield return new DecodedLine(code.Length, padding + name);
                        yield return new DecodedLine(code.Length, padding + "{");
                        indent += 2;
                    }
                    else
                    {
                        indent = Math.Max(0, indent - 2);
                        yield return new DecodedLine(code.Length, new string(' ', indent) + "} // end " + name);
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

        private struct Reader
        {
            private readonly ReadOnlyMemory<byte> _code;

            internal Reader(ReadOnlyMemory<byte> code) => _code = code;

            internal int Position { get; private set; }

            internal ReadOnlySpan<byte> Read(int size)
            {
                if (size > _code.Length - Position)
                {
                    throw new DiagnosticsException($"Truncated IL at IL_{Position:x4}.");
                }
                ReadOnlySpan<byte> bytes = _code.Span.Slice(Position, size);
                Position += size;
                return bytes;
            }

            internal byte ReadByte() => Read(1)[0];

            internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Read(4));
        }
    }
}
