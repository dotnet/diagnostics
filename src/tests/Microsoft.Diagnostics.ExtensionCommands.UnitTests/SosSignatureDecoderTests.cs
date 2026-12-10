// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests
{
    public sealed class SosSignatureDecoderTests
    {
        [Theory]
        [InlineData(new byte[] { 0x15, 0x12, 0x05, 0x02, 0x1D, 0x08, 0x1E, 0x80, 0x80 }, "Class 0x01000001<SZArray I4,!!128>")]
        [InlineData(new byte[] { 0x14, 0x08, 0x02, 0x00, 0x02, 0x7B, 0x06 }, "MDArray {I4, 2 0 2 -3 3 }")]
        [InlineData(new byte[] { 0x1F, 0x04, 0x10, 0x08 }, "CMOD_REQD 0x02000001 ByRef I4")]
        [InlineData(new byte[] { 0x1B, 0x01, 0x01, 0x08, 0x09 }, "FnPtr [C]I4(U4)")]
        [InlineData(new byte[] { 0x12, 0x06 }, "Class 1b000001")]
        public void ReadsSignatureElements(byte[] bytes, string expected)
        {
            Assert.Equal(expected, Create(bytes).ReadElement());
        }

        [Theory]
        [InlineData(new byte[] { 0x30, 0x01, 0x01, 0x01, 0x1E, 0x00 }, "[DEFAULT] [hasThis] [generic:1] Void (!!0)")]
        [InlineData(new byte[] { 0x05, 0x02, 0x01, 0x08, 0x41, 0x0E }, "[VARARG] Void (I4,<ELEMENT_TYPE_SENTINEL> String)")]
        [InlineData(new byte[] { 0x06, 0x1D, 0x08 }, "[FIELD] SZArray I4 ")]
        public void ReadsWholeSignaturesAcrossPartialReads(byte[] bytes, string expected)
        {
            Assert.Equal(expected, Create(bytes).ReadSignature());
        }

        [Theory]
        [InlineData(new byte[] { 0x12, 0x80 })]
        [InlineData(new byte[] { 0x12, 0xFF })]
        public void RejectsIncompleteOrInvalidCompressedTokens(byte[] bytes)
        {
            Assert.StartsWith("Invalid signature:", Assert.Throws<DiagnosticsException>(() => Create(bytes).ReadElement()).Message);
        }

        [Fact]
        public void ReadsRuntimeInternalTypePointer()
        {
            SosSignatureDecoder decoder = new(new SignatureMemory([0x21, 0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0]), 0,
                null, methodTable => methodTable == 0x12345678 ? "System.String" : null, default);
            Assert.Equal("INTERNAL MT 12345678 System.String", decoder.ReadElement());
        }

        private static SosSignatureDecoder Create(byte[] bytes) => new(new SignatureMemory(bytes), 0, null, null, default);

        private sealed class SignatureMemory(byte[] bytes) : IMemoryService
        {
            public int PointerSize => 8;

            public bool ReadMemory(ulong address, Span<byte> buffer, out int bytesRead)
            {
                bytesRead = address < (ulong)bytes.Length ? Math.Min(Math.Min(buffer.Length, 2), bytes.Length - (int)address) : 0;
                if (bytesRead != 0)
                {
                    bytes.AsSpan((int)address, bytesRead).CopyTo(buffer);
                }
                return bytesRead != 0;
            }

            public bool WriteMemory(ulong address, Span<byte> buffer, out int bytesWritten) => throw new NotSupportedException();
        }
    }
}
