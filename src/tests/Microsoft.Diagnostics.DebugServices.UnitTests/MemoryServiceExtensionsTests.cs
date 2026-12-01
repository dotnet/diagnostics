// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Xunit;

namespace Microsoft.Diagnostics.DebugServices.UnitTests
{
    public class MemoryServiceExtensionsTests
    {
        [Theory]
        [InlineData(4)]
        [InlineData(8)]
        public void ReadPointerRejectsShortReads(int pointerSize)
        {
            const ulong Start = 0x1000;
            ulong address = Start;
            IMemoryService memory = new TestMemory(pointerSize, pointerSize - 1);

            Assert.False(memory.ReadPointer(ref address, out ulong value));
            Assert.Equal(0UL, value);
            Assert.Equal(Start, address);
        }

        private sealed class TestMemory(int pointerSize, int readableBytes) : IMemoryService
        {
            public int PointerSize => pointerSize;

            public bool ReadMemory(ulong address, Span<byte> buffer, out int bytesRead)
            {
                bytesRead = Math.Min(buffer.Length, readableBytes);
                buffer[..bytesRead].Fill(0xff);
                return bytesRead > 0;
            }

            public bool WriteMemory(ulong address, Span<byte> buffer, out int bytesWritten) => throw new NotSupportedException();
        }
    }
}
