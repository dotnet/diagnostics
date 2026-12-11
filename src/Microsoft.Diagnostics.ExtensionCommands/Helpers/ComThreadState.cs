// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal readonly record struct ComThreadState(ulong Address, uint Flags)
    {
        private const uint ApartmentThreaded = 0x80;
        private const uint MultiThreaded = 0x100;
        private const uint InNeutralApartment = 0x800;

        // TEB.ReservedForOle (winternl.h) points to SOleTlsData.
        //
        // SOleTlsData's stable prefix, from the former src\SOS\Strike\ntinfo.h:
        // https://github.com/dotnet/diagnostics/blob/52a4d7786d72a72936892827d22cd27e920e0e30/src/SOS/Strike/ntinfo.h
        // +-----------------+---------+--------+--------+
        // | Field           | Type    | 32-bit | 64-bit |
        // +-----------------+---------+--------+--------+
        // | pvThreadBase    | pointer | 0x00   | 0x00   |
        // | pSmAllocator    | pointer | 0x04   | 0x08   |
        // | dwApartmentID   | DWORD   | 0x08   | 0x10   |
        // | dwFlags         | DWORD   | 0x0c   | 0x14   |
        // | TlsMapIndex     | LONG    | 0x10   | 0x18   |
        // | padding         |         |   -    | 0x1c   |
        // | ppTlsSlot       | pointer | 0x14   | 0x20   |
        // | cComInits       | DWORD   | 0x18   | 0x28   |
        // | cOleInits       | DWORD   | 0x1c   | 0x2c   |
        // | cCalls          | DWORD   | 0x20   | 0x30   |
        // | padding         |         |   -    | 0x34   |
        // | pCallInfo       | pointer | 0x24   | 0x38   |
        // | pFreeAsyncCall  | pointer | 0x28   | 0x40   |
        // | pFreeClientCall | pointer | 0x2c   | 0x48   |
        // | pObjServer      | pointer | 0x30   | 0x50   |
        // | dwTIDCaller     | DWORD   | 0x34   | 0x58   |
        // | padding         |         |   -    | 0x5c   |
        // | pCurrentCtx     | pointer | 0x38   | 0x60   |
        // +-----------------+---------+--------+--------+

        internal string Apartment => (Flags & ApartmentThreaded) != 0 ? "STA" : (Flags & MultiThreaded) != 0 ? "MTA" : (Flags & InNeutralApartment) != 0 ? "NTA" : "Ukn";

        internal static ComThreadState? Read(IMemoryService memory, ulong teb)
        {
            bool is64Bit = memory.PointerSize == 8;
            ulong reservedForOleOffset = is64Bit ? 0x1758UL : 0xf80UL;
            ulong flagsOffset = is64Bit ? 0x14UL : 0x0cUL;
            if (teb == 0 || !memory.ReadPointer(teb + reservedForOleOffset, out ulong ole) || ole == 0 ||
                !memory.ReadDword(ole + flagsOffset, out uint flags))
            {
                return null;
            }
            return new ComThreadState(ole, flags);
        }

        internal (uint ApartmentId, uint CallerThreadId, ulong Context) ReadDetails(IMemoryService memory)
        {
            // Read each field independently: a reduced dump may not contain the whole structure.
            bool is64Bit = memory.PointerSize == 8;
            memory.ReadDword(Address + (is64Bit ? 0x10UL : 0x08UL), out uint apartmentId);
            memory.ReadDword(Address + (is64Bit ? 0x58UL : 0x34UL), out uint callerThreadId);
            memory.ReadPointer(Address + (is64Bit ? 0x60UL : 0x38UL), out ulong context);
            return (apartmentId, callerThreadId, context);
        }
    }
}
