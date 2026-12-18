// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests
{
    public sealed class StackReturnAddressTests
    {
        [Fact]
        public void X64ResolvesRipRelativeCallThroughJumpThunk()
        {
            byte[] code = new byte[0x40];
            // call [rip + 0xA] -> 0x1020; jmp short -> 0x1028.
            byte[] call = [0xFF, 0x15, 0x0A, 0, 0, 0];
            call.CopyTo(code, 0);
            code[0x10] = 0x20;
            code[0x11] = 0x10;
            code[0x20] = 0xEB;
            code[0x21] = 6;
            StackReturnAddress decoder = new(new CodeMemory(code, 8), Architecture.X64, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x1006, out ulong address, out ulong? callee));
            Assert.Equal(0x1006UL, address);
            Assert.Equal(0x1028UL, callee);
        }

        [Theory]
        [InlineData(Architecture.X86, 4, 0x1000UL)]
        [InlineData(Architecture.X64, 8, 0x1_0000_1000UL)]
        public void ResolvesIndirectCallAndJumpUsingTargetAddressing(Architecture architecture, int pointerSize, ulong start)
        {
            byte[] code = new byte[0x40];
            // FF 15 reads a pointer at start + 0x10; FF 25 at start + 0x20 reads one at start + 0x18.
            code[0] = 0xFF;
            code[1] = 0x15;
            code[0x20] = 0xFF;
            code[0x21] = 0x25;
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(2), pointerSize == 4 ? (int)(start + 0x10) : 0x0A);
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(0x22), pointerSize == 4 ? (int)(start + 0x18) : -0x0E);
            BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(0x10), start + 0x20);
            BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(0x18), start + 0x30);
            StackReturnAddress decoder = new(new CodeMemory(code, pointerSize, start), architecture, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(start + 6, out _, out ulong? callee));
            Assert.Equal(start + 0x30, callee);
        }

        [Theory]
        [InlineData(0x1000UL, -21)]
        [InlineData(0x1020UL, 11)]
        public void X86ResolvesDirectCallsRelativeToTheReturnAddress(ulong target, int displacement)
        {
            byte[] code = new byte[0x28];
            code[0x10] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(0x11), displacement);
            StackReturnAddress decoder = new(new CodeMemory(code, 4), Architecture.X86, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x1015, out _, out ulong? callee));
            Assert.Equal(target, callee);
        }

        [Theory]
        [InlineData("E90B000000", 0x1020UL)]   // jmp rel32, forward
        [InlineData("E9EBFFFFFF", 0x1000UL)]   // jmp rel32, backward
        [InlineData("FFE0", 0x1010UL)]         // jmp rax: no register context
        [InlineData("FF25F4010000", 0x1010UL)] // jmp [rip + disp32]: unreadable pointer
        [InlineData("EB7F", 0x1010UL)]         // jmp rel8: unreadable code at destination
        public void X64FollowsNearJumpsOrKeepsTheOriginalCallee(string thunk, ulong expected)
        {
            byte[] code = new byte[0x28];
            byte[] call = [0xE8, 0x03, 0, 0, 0]; // call at 0x1008, returning to 0x100D and targeting 0x1010.
            call.CopyTo(code, 8);
            Convert.FromHexString(thunk).CopyTo(code, 0x10);
            StackReturnAddress decoder = new(new CodeMemory(code, 8), Architecture.X64, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x100D, out _, out ulong? callee));
            Assert.Equal(expected, callee);
        }

        [Theory]
        [InlineData("E900")] // Truncated rel32.
        [InlineData("FF25")] // Missing disp32.
        public void X64KeepsOriginalCalleeWhenASecondThunkIsTruncated(string instruction)
        {
            byte[] finalThunk = Convert.FromHexString(instruction);
            byte[] code = new byte[0x20 + finalThunk.Length];
            byte[] call = [0xE8, 0x0B, 0, 0, 0]; // call 0x1010
            call.CopyTo(code, 0);
            code[0x10] = 0xEB;
            code[0x11] = 0x0E; // jmp short to 0x1020
            finalThunk.CopyTo(code, 0x20);
            StackReturnAddress decoder = new(new CodeMemory(code, 8), Architecture.X64, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Equal(0x1010UL, callee);
        }

        [Fact]
        public void X64KeepsOriginalCalleeWhenJumpThunksCycle()
        {
            byte[] code = new byte[0x28];
            // call 0x1010; jmp near to 0x1020; jmp short back to 0x1010.
            byte[] call = [0xE8, 0x0B, 0, 0, 0];
            byte[] jump = [0xE9, 0x0B, 0, 0, 0];
            call.CopyTo(code, 0);
            jump.CopyTo(code, 0x10);
            code[0x20] = 0xEB;
            code[0x21] = 0xEE;
            StackReturnAddress decoder = new(new CodeMemory(code, 8, maxReads: 100), Architecture.X64, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Equal(0x1010UL, callee);
        }

        [Theory]
        [InlineData("FF10")]           // call [eax]
        [InlineData("FF5008")]         // call [eax + disp8]
        [InlineData("FF548808")]       // call [eax + ecx*4 + disp8]
        [InlineData("FF9078563412")]   // call [eax + disp32]
        [InlineData("FF948878563412")] // call [eax + ecx*4 + disp32]
        public void X86RecognizesIndirectCallsWithoutRegisters(string instruction)
        {
            byte[] code = Convert.FromHexString(instruction);
            StackReturnAddress decoder = new(new CodeMemory(code, 4), Architecture.X86, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x1000 + (uint)code.Length, out _, out ulong? callee));
            Assert.Null(callee);
        }

        [Theory]
        [InlineData("FF1502000000000020100000", 6, true)] // Indirect call with only half a pointer in memory.
        [InlineData("FF150200000000002010000000000000", 6, true)] // Complete pointer to unreadable code.
        [InlineData("FF15FA010000", 6, true)]           // Indirect call with no pointer in memory.
        [InlineData("FF15020000", 6, false)]             // Truncated indirect call instruction.
        [InlineData("E80B000000", 5, false)]             // Direct call into unreadable memory.
        public void X64DistinguishesAnUnknownCalleeFromAnInvalidCandidate(string instruction, uint length, bool recognized)
        {
            StackReturnAddress decoder = new(new CodeMemory(Convert.FromHexString(instruction), 8), Architecture.X64, OSPlatform.Windows);

            Assert.Equal(recognized, decoder.TryDecode(0x1000 + length, out _, out ulong? callee));
            Assert.Null(callee);
        }

        [Fact]
        public void X86DistinguishesIndirectCallFromUnreadableOrNonCallBytes()
        {
            StackReturnAddress decoder = new(new CodeMemory([0xFF, 0xD0, 0x90], 4), Architecture.X86, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0x1002, out _, out ulong? callee));
            Assert.Null(callee);
            Assert.False(decoder.TryDecode(0x1003, out _, out _));
            Assert.False(decoder.TryDecode(0x1001, out _, out _));
        }

        [Fact]
        public void Arm64StripsAuthenticationBitsAndSignExtendsBackwardCall()
        {
            StackReturnAddress decoder = new(new CodeMemory([0xFE, 0xFF, 0xFF, 0x97], 8), Architecture.Arm64, OSPlatform.Windows);

            Assert.True(decoder.TryDecode(0xABCD000000001004, out ulong address, out ulong? callee));
            Assert.Equal(0x1004UL, address);
            Assert.Equal(0xFF8UL, callee);
            Assert.False(decoder.TryDecode(0x1005, out _, out _));
        }

        [Theory]
        [InlineData(true, 0x1000UL)]
        [InlineData(false, 0x0000_8000_0000_1000UL)]
        public void Arm64AppliesTheTargetPlatformAddressMask(bool windows, ulong start)
        {
            byte[] code = [0x02, 0x00, 0x00, 0x94]; // BL +8
            StackReturnAddress decoder = new(new CodeMemory(code, 8, start), Architecture.Arm64, windows ? OSPlatform.Windows : OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0xABCD_8000_0000_1004UL, out ulong address, out ulong? callee));
            Assert.Equal(start + 4, address);
            Assert.Equal(start + 8, callee);
        }

        [Fact]
        public void ThumbRequiresThumbBitAndRecognizesRegisterCall()
        {
            StackReturnAddress decoder = new(new CodeMemory([0x98, 0x47], 4), Architecture.Arm, OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0x1003, out ulong address, out ulong? callee));
            Assert.Equal(0x1003UL, address);
            Assert.Null(callee);
            Assert.False(decoder.TryDecode(0x1002, out _, out _));
        }

        [Theory]
        [InlineData("d63f0060", true)]  // BLR x3
        [InlineData("d61f0060", false)] // BR x3
        public void Arm64DistinguishesRegisterCallsFromPlainBranches(string encoding, bool recognized)
        {
            byte[] code = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(code, Convert.ToUInt32(encoding, 16));
            StackReturnAddress decoder = new(new CodeMemory(code, 8), Architecture.Arm64, OSPlatform.Linux);

            Assert.Equal(recognized, decoder.TryDecode(0x1004, out _, out ulong? callee));
            Assert.Null(callee);
        }

        [Theory]
        [InlineData(0xF808, 0x1016UL)] // BL uses the PC as-is.
        [InlineData(0xE808, 0x1014UL)] // BLX aligns the PC down to a four-byte boundary.
        public void ThumbImmediateCallsUseTheCorrectPcBase(int secondHalfword, ulong expected)
        {
            byte[] code = new byte[0x20];
            // Place the 32-bit instruction at 0x1002, with a displacement of +0x10.
            BinaryPrimitives.WriteUInt16LittleEndian(code.AsSpan(2), 0xF000);
            BinaryPrimitives.WriteUInt16LittleEndian(code.AsSpan(4), (ushort)secondHalfword);
            StackReturnAddress decoder = new(new CodeMemory(code, 4), Architecture.Arm, OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0x1007, out ulong address, out ulong? callee));
            Assert.Equal(0x1007UL, address);
            Assert.Equal(expected, callee);
        }

        [Fact]
        public void ThumbFollowsLiteralLoadIntoProgramCounter()
        {
            byte[] code = new byte[0x30];
            // BL 0x1014; LDR.W PC, [PC, #4] reads the Thumb address stored at 0x101C.
            byte[] call = [0x00, 0xF0, 0x08, 0xF8];
            byte[] jump = [0xDF, 0xF8, 0x04, 0xF0];
            call.CopyTo(code, 0);
            jump.CopyTo(code, 0x14);
            BinaryPrimitives.WriteUInt32LittleEndian(code.AsSpan(0x1C), 0x1025);
            StackReturnAddress decoder = new(new CodeMemory(code, 4), Architecture.Arm, OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Equal(0x1024UL, callee);
        }

        [Fact]
        public void ThumbKeepsTheCalleeWhenItsLiteralLoadIsNotAJump()
        {
            // BL 0x1004; LDR.W r1, [PC, #4]. Loading r1 does not transfer control.
            byte[] code = [0x00, 0xF0, 0x00, 0xF8, 0xDF, 0xF8, 0x04, 0x10];
            StackReturnAddress decoder = new(new CodeMemory(code, 4), Architecture.Arm, OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Equal(0x1004UL, callee);
        }

        [Theory]
        [InlineData("D1F804F0")] // LDR.W PC, [r1, #4]
        [InlineData("DFF804F0")] // LDR.W PC, [PC, #4]
        [InlineData("5FF804F0")] // LDR.W PC, [PC, #-4]
        [InlineData("50F821F0")] // LDR.W PC, [r0, r1, LSL #2]
        public void ThumbRecognizesIndirectBranchesThroughProgramCounterLoads(string instruction)
        {
            StackReturnAddress decoder = new(new CodeMemory(Convert.FromHexString(instruction), 4), Architecture.Arm, OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Null(callee);
        }

        [Theory]
        [InlineData("DFF804F0", 0x1028UL)] // LDR.W PC, [PC, #4]: follows the thunk.
        [InlineData("DFF804C0", 0x1014UL)] // Another LDR.W r12: does not jump.
        [InlineData("DFF80410", 0x1014UL)] // LDR.W r1: does not jump.
        [InlineData("00BF", 0x1014UL)]     // A complete Thumb NOP at the end of readable memory.
        public void ThumbArgumentLoadOnlyFollowsAProgramCounterLoad(string nextInstruction, ulong expected)
        {
            byte[] next = Convert.FromHexString(nextInstruction);
            byte[] code = new byte[next.Length == 2 ? 0x1A : 0x30];
            byte[] call = [0x00, 0xF0, 0x08, 0xF8];         // BL 0x1014
            byte[] argumentLoad = [0xDF, 0xF8, 0x00, 0xC0]; // LDR.W r12, [PC, #0]
            call.CopyTo(code, 0);
            argumentLoad.CopyTo(code, 0x14);
            next.CopyTo(code, 0x18);
            if (next.Length == 4)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(code.AsSpan(0x20), 0x1029);
            }
            StackReturnAddress decoder = new(new CodeMemory(code, 4), Architecture.Arm, OSPlatform.Linux);

            Assert.True(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Equal(expected, callee);
        }

        [Theory]
        [InlineData("00F008F8")]                 // BL into unreadable code.
        [InlineData("00F000F8DFF8")]             // BL to the first half of a truncated LDR.
        [InlineData("00F000F8DFF808F0")]         // BL to an LDR whose literal is unreadable.
        [InlineData("00F000F8DFF800C0")]         // BL to an r12 load with no next instruction.
        [InlineData("00F000F8DFF800C0DFF8")]     // BL to an r12 load followed by a truncated LDR.
        [InlineData("00F000F8DFF800F005100000")] // BL to an LDR thunk that jumps back to itself.
        public void ThumbRejectsCallsWhoseThunkCannotBeResolved(string instructions)
        {
            StackReturnAddress decoder = new(new CodeMemory(Convert.FromHexString(instructions), 4, maxReads: 150), Architecture.Arm, OSPlatform.Linux);

            Assert.False(decoder.TryDecode(0x1005, out _, out ulong? callee));
            Assert.Null(callee);
        }

        [Theory]
        [InlineData((Architecture)6)] // LoongArch64
        [InlineData((Architecture)9)] // RISC-V 64
        public void ArchitecturesWithoutANativeDecoderDoNotRecognizeCandidates(Architecture architecture)
        {
            StackReturnAddress decoder = new(new CodeMemory([], 8, maxReads: 0), architecture, OSPlatform.Linux);

            Assert.False(decoder.TryDecode(0x1004, out _, out ulong? callee));
            Assert.Null(callee);
        }

        private sealed class CodeMemory(byte[] code, int pointerSize, ulong start = 0x1000, int maxReads = int.MaxValue) : IMemoryService
        {
            private int _reads;

            public int PointerSize => pointerSize;

            public bool ReadMemory(ulong address, Span<byte> buffer, out int bytesRead)
            {
                Assert.True(++_reads <= maxReads, "Instruction reads exceeded the test's limit.");
                ulong offset = unchecked(address - start);
                if (offset >= (ulong)code.Length)
                {
                    bytesRead = 0;
                    return false;
                }
                bytesRead = Math.Min(buffer.Length, code.Length - (int)offset);
                code.AsSpan((int)offset, bytesRead).CopyTo(buffer);
                return bytesRead != 0;
            }

            public bool WriteMemory(ulong address, Span<byte> buffer, out int bytesWritten) => throw new NotSupportedException();
        }
    }
}
