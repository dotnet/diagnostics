// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class StackReturnAddress(IMemoryService memory, Architecture architecture, OSPlatform operatingSystem)
    {
        private const int MaxThunkHops = 32;

        // A null callee represents a recognized call whose target is unknown.
        public bool TryDecode(ulong address, out ulong returnAddress, out ulong? callee)
        {
            returnAddress = architecture switch
            {
                Architecture.Arm64 when operatingSystem == OSPlatform.Windows => address & 0x00007FFFFFFFFFFFUL,
                Architecture.Arm64 => address & 0x0000FFFFFFFFFFFFUL,
                _ => address,
            };
            callee = null;
            return architecture switch
            {
                Architecture.X86 or Architecture.X64 => TryDecodeX86(returnAddress, out callee),
                Architecture.Arm => TryDecodeThumb(returnAddress, out callee),
                Architecture.Arm64 => TryDecodeArm64(returnAddress, out callee),
                _ => false,
            };
        }

        private bool TryDecodeX86(ulong address, out ulong? callee)
        {
            callee = null;
            Span<byte> code = stackalloc byte[7];
            // Read only the call lengths needed when a candidate is near a page boundary.
            if (address < 2)
            {
                return false;
            }
            bool readAll = address >= 7 && Read(address - 7, code);

            // E8 rel32: direct near call with a signed displacement from the return address.
            if ((readAll || (address >= 5 && Read(address - 5, code[^5..]))) && code[^5] == 0xE8)
            {
                ulong target = Add(address, BinaryPrimitives.ReadInt32LittleEndian(code[^4..]));
                if (memory.ReadPointer(target, out _))
                {
                    callee = FollowX86Jumps(target);
                    return true;
                }
            }
            if (readAll || (address >= 6 && Read(address - 6, code[^6..])))
            {
                // FF 15 disp32: indirect call through [disp32] on x86 or [RIP + disp32] on x64.
                if (code[^6] == 0xFF && code[^5] == 0x15)
                {
                    if (memory.ReadPointer(IndirectX86Address(address, code[^4..]), out ulong target) &&
                        memory.ReadPointer(target, out _))
                    {
                        callee = FollowX86Jumps(target);
                    }
                    return true;
                }
                // FF /2 with mod=10b: call through [base + disp32], without a SIB byte.
                if (code[^6] == 0xFF && (code[^5] & 0xF8) == 0x90 && (code[^5] & 7) != 4)
                {
                    return true;
                }
            }
            // FF 94: call through a SIB address with a 32-bit displacement.
            if (readAll && code[^7] == 0xFF && code[^6] == 0x94)
            {
                return true;
            }
            // FF 54: call through a SIB address with an 8-bit displacement.
            if ((readAll || (address >= 4 && Read(address - 4, code[^4..]))) && code[^4] == 0xFF && code[^3] == 0x54)
            {
                return true;
            }
            // FF /2 with mod=01b: call through [base + disp8], without a SIB byte.
            if ((readAll || (address >= 3 && Read(address - 3, code[^3..]))) && code[^3] == 0xFF &&
                (code[^2] & 0xF8) == 0x50 && (code[^2] & 7) != 4)
            {
                return true;
            }
            if ((!readAll && !Read(address - 2, code[^2..])) || code[^2] != 0xFF)
            {
                return false;
            }
            // FF /2 with mod=00b or 11b: call through [register] or directly through a register.
            return ((code[^1] & 0xF8) == 0x10 && (code[^1] & 7) is not (4 or 5)) ||
                ((code[^1] & 0xF8) == 0xD0 && (code[^1] & 7) != 4);
        }

        private ulong FollowX86Jumps(ulong address)
        {
            ulong original = address;
            Span<byte> code = stackalloc byte[6];
            for (int i = 0; i < MaxThunkHops && Read(address, code[..2]); i++)
            {
                // EB cb: short jump with an 8-bit signed displacement from the next instruction.
                if (code[0] == 0xEB)
                {
                    address = Add(address + 2, unchecked((sbyte)code[1]));
                }
                // E9 cd: near jump with a 32-bit signed displacement from the next instruction.
                else if (code[0] == 0xE9)
                {
                    if (!Read(address + 1, code[..4]))
                    {
                        return original;
                    }
                    address = Add(address + 5, BinaryPrimitives.ReadInt32LittleEndian(code));
                }
                // FF /4: the ModR/M reg field (bits 5:3) selects an indirect near jump.
                else if (code[0] == 0xFF && (code[1] & 0x38) == 0x20)
                {
                    // ModR/M 25 means [disp32] on x86 or [RIP + disp32] on x64.
                    if (code[1] != 0x25 || !Read(address + 2, code[..4]) ||
                        !memory.ReadPointer(IndirectX86Address(address + 6, code), out address))
                    {
                        return original;
                    }
                }
                else
                {
                    return address;
                }
            }
            return original;
        }

        private bool TryDecodeArm64(ulong address, out ulong? callee)
        {
            callee = null;
            Span<byte> code = stackalloc byte[4];
            if (address < 4 || (address & 3) != 0 || !Read(address - 4, code))
            {
                return false;
            }
            uint instruction = BinaryPrimitives.ReadUInt32LittleEndian(code);
            // BL: sign-extend the 26-bit immediate scaled by four, relative to the call.
            if ((instruction & 0xFC000000) == 0x94000000)
            {
                int offset = unchecked((int)(instruction << 6)) >> 4;
                callee = Add(address - 4, offset);
                return true;
            }
            return (instruction & 0xFFFFFC1F) == 0xD63F0000; // BLR: branch with link through a register.
        }

        private bool TryDecodeThumb(ulong address, out ulong? callee)
        {
            callee = null;
            if ((address & 1) == 0 || address < 3)
            {
                return false;
            }
            address &= ~1UL;
            Span<byte> code = stackalloc byte[4];
            if (address >= 4 && Read(address - 4, code))
            {
                int first = BinaryPrimitives.ReadUInt16LittleEndian(code);
                int second = BinaryPrimitives.ReadUInt16LittleEndian(code[2..]);
                // Thumb BL and BLX split the PC-relative displacement across two halfwords.
                bool blx = (second & 0xD001) == 0xC000;
                if ((first & 0xF800) == 0xF000 && ((second & 0xD000) == 0xD000 || blx))
                {
                    int sign = (first >> 10) & 1;
                    int i1 = (~(second >> 13) ^ sign) & 1;
                    int i2 = (~(second >> 11) ^ sign) & 1;
                    int offset = ((sign << 24) | (i1 << 23) | (i2 << 22) | ((first & 0x3FF) << 12) | ((second & 0x7FF) << 1)) << 7 >> 7;
                    ulong target = FollowThumbJumps(Add(blx ? address & ~3UL : address, offset));
                    if (target != 0)
                    {
                        callee = target;
                        return true;
                    }
                }
                // LDR PC forms: base + immediate, PC-relative literal, or base + scaled register.
                else if (((first & 0xFFF0) == 0xF8D0 && (second & 0xF000) == 0xF000) ||
                    ((first & 0xFF7F) == 0xF85F && (second & 0xF000) == 0xF000) ||
                    ((first & 0xFFF0) == 0xF850 && (second & 0xFFC0) == 0xF000))
                {
                    return true;
                }
            }
            // The one-halfword BLX form branches with link through a register.
            return Read(address - 2, code[..2]) && (BinaryPrimitives.ReadUInt16LittleEndian(code) & 0xFF87) == 0x4780;
        }

        private ulong FollowThumbJumps(ulong address)
        {
            Span<byte> code = stackalloc byte[4];
            for (int i = 0; i < MaxThunkHops; i++)
            {
                if (!Read(address, code[..2]))
                {
                    return 0;
                }
                // F8DF starts a Thumb LDR from [PC + imm12]; the second halfword names the destination register.
                if (BinaryPrimitives.ReadUInt16LittleEndian(code) != 0xF8DF)
                {
                    return address;
                }
                if (!Read(address + 2, code[..2]))
                {
                    return 0;
                }
                int operand = BinaryPrimitives.ReadUInt16LittleEndian(code);
                ulong instruction = address;
                // A thunk may load r12 with an argument before loading the jump target into PC (r15).
                if ((operand >> 12) == 12)
                {
                    instruction += 4;
                    if (!Read(instruction, code[..2]))
                    {
                        return 0;
                    }
                    if (BinaryPrimitives.ReadUInt16LittleEndian(code) != 0xF8DF)
                    {
                        return address;
                    }
                    if (!Read(instruction + 2, code[..2]))
                    {
                        return 0;
                    }
                    operand = BinaryPrimitives.ReadUInt16LittleEndian(code);
                }
                if ((operand >> 12) != 15)
                {
                    return address;
                }
                ulong literal = (instruction & ~3UL) + 4 + (uint)(operand & 0xFFF);
                if (!memory.ReadPointer(literal, out address))
                {
                    return 0;
                }
                address &= ~1UL;
            }
            return 0;
        }

        private ulong IndirectX86Address(ulong nextInstruction, ReadOnlySpan<byte> operand) => architecture == Architecture.X64
            ? Add(nextInstruction, BinaryPrimitives.ReadInt32LittleEndian(operand))
            : BinaryPrimitives.ReadUInt32LittleEndian(operand);

        private ulong Add(ulong address, int offset)
        {
            ulong result = unchecked(address + (ulong)offset);
            return memory.PointerSize == 4 ? unchecked((uint)result) : result;
        }

        private bool Read(ulong address, Span<byte> bytes) =>
            memory.ReadMemory(address, bytes, out int bytesRead) && bytesRead == bytes.Length;
    }
}
