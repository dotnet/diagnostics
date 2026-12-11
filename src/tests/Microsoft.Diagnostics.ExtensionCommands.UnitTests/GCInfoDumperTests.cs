// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.DebugServices;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests;

public class GCInfoDumperTests
{
    [Fact]
    public void LegacyX86Dumper_HugeArgTabSize_TerminatesWithTruncatedMessage()
    {
        // Header: methodSize=0x20, infoHdr=0x4F (non-EBP, non-interruptible, no untracked/varptr),
        // pointer table: 0xFB (extended call), v=0x00, curOffs=0, argCnt=0, argTabSize=0xFFFFFFF2 (negative as int).
        byte[] blob =
        [
            0x20, 0x4F,
            0xFB, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0xF2, 0xFF, 0xFF, 0xFF,
        ];
        StringConsoleService console = new();

        Dump(console, Architecture.X86, blob, gcVersion: 4);

        Assert.Contains("<truncated GC info>", console.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyX86Dumper_TruncatedBlob_PrintsTruncatedMessageInsteadOfThrowing()
    {
        byte[] blob = [0x20, 0x80]; // continuation bit set with no following byte
        StringConsoleService console = new();

        Dump(console, Architecture.X86, blob, gcVersion: 4);

        Assert.Contains("<truncated GC info>", console.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyDumper_MalformedHighCounts_TerminatesWithTruncatedMessage()
    {
        // All 0xFF bytes force huge var-length counts for codeLength/safePoints/ranges/slots.
        byte[] blob = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        StringConsoleService console = new();

        Dump(console, Architecture.X64, blob, gcVersion: 4);

        Assert.Contains("<truncated GC info>", console.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyX86Dumper_ValidMinimalMethod_FormatsX86HeaderAndEpilog()
    {
        // methodSize=0x20, infoHdr index 1 (PrologSize=0, EpilogSize=1, EpilogCount=1, EpilogAtEnd=true),
        // pointer table terminator 0xFF.
        byte[] blob = [0x20, 0x01, 0xFF];
        StringConsoleService console = new();

        Dump(console, Architecture.X86, blob, gcVersion: 4);

        Assert.Contains("Code size: 20", console.Text, StringComparison.Ordinal);
        Assert.Contains("X86 epilog size: 1, count: 1", console.Text, StringComparison.Ordinal);
        Assert.Contains("X86 epilog offsets: 1f", console.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyDumper_ValidX64SlimMethod_FormatsHeader()
    {
        // x64 v4 slim header: bit0=0 (slim), bit1=0 (no frame reg),
        // codeLength (base 8, 9 bits: 8 data bits + 0 continuation) = 0x20,
        // numSafePoints (base 2) = 0, hasRegisters=0, hasStackSlots=0.
        // Bits LSB-first: 0, 0, [0x20 in 8 bits = 00000100], 0 (cont), 0,0,0 (safePoints), 0, 0
        // Byte 0: 0x20 << 2 = 0x80; Byte 1..3: 0x00
        byte[] blob = [0x80, 0x00, 0x00, 0x00];
        StringConsoleService console = new();

        Dump(console, Architecture.X64, blob, gcVersion: 4);

        Assert.Contains("Prolog size: 0", console.Text, StringComparison.Ordinal);
        Assert.Contains("Code size: 20", console.Text, StringComparison.Ordinal);
    }

    private static void Dump(IConsoleService console, Architecture architecture, byte[] blob, uint gcVersion)
    {
        const ulong BaseAddress = 0x1000;
        ByteArrayMemoryService memory = new(BaseAddress, blob, architecture is Architecture.X86 or Architecture.Arm ? 4 : 8);
        RawGCInfoDecoder.Dump(console, memory, architecture, BaseAddress, gcVersion);
    }

    private sealed class ByteArrayMemoryService(ulong baseAddress, byte[] data, int pointerSize) : IMemoryService
    {
        public int PointerSize { get; } = pointerSize;

        public bool ReadMemory(ulong address, Span<byte> buffer, out int bytesRead)
        {
            if (address < baseAddress || address - baseAddress >= (ulong)data.Length)
            {
                bytesRead = 0;
                return false;
            }
            int offset = (int)(address - baseAddress);
            bytesRead = Math.Min(buffer.Length, data.Length - offset);
            data.AsSpan(offset, bytesRead).CopyTo(buffer);
            return bytesRead > 0;
        }

        public bool WriteMemory(ulong address, Span<byte> buffer, out int bytesWritten)
        {
            bytesWritten = 0;
            return false;
        }
    }

    private sealed class StringConsoleService : IConsoleService
    {
        private readonly StringBuilder _sb = new();

        public string Text => _sb.ToString();
        public CancellationToken CancellationToken { get; set; }
        public int WindowWidth => 120;
        public bool SupportsDml => false;

        public void Write(string value) => _sb.Append(value);
        public void WriteString(OutputType type, OutputLevel level, string value) => _sb.Append(value);
        public void WriteWarning(string value) => _sb.Append(value);
        public void WriteError(string value) => _sb.Append(value);
        public void WriteDml(string value) => _sb.Append(value);
        public void WriteDmlExec(string text, string action) => _sb.Append(text);
    }
}
