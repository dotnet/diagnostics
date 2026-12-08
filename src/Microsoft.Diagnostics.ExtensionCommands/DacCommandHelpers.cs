// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal static class DacCommandHelpers
    {
        private const int NameCapacity = 512;

        public static string FormatDacAddress(ClrDataAddress address, int pointerSize, bool upperCase = false) => ToTargetAddress(address, pointerSize).ToString(
            pointerSize == 4 ? (upperCase ? "X8" : "x8") : (upperCase ? "X16" : "x16"));

        public static void WriteDacAddressLink(IConsoleService console, ClrDataAddress address, int pointerSize, string command, bool dml, bool forceDml = false)
        {
            string value = FormatDacAddress(address, pointerSize);
            console.WriteDmlExec(value, dml && address != 0 ? $"!{command} /d {value}" : null, forceDml);
        }

        public static string ReadNullTerminatedString(ReadOnlySpan<char> buffer)
        {
            int terminator = buffer.IndexOf('\0');
            return (terminator >= 0 ? buffer[..terminator] : buffer).ToString();
        }

        public static unsafe string ReadDacString(DacStringGetter getter)
        {
            char* buffer = stackalloc char[NameCapacity];
            uint needed = 0;
            int status = getter(NameCapacity, buffer, &needed);
            if (needed <= NameCapacity)
            {
                return status >= 0 && needed != 0 ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)needed)) : null;
            }

            if (needed > int.MaxValue)
            {
                return null;
            }

            char[] rented = ArrayPool<char>.Shared.Rent((int)needed);
            try
            {
                fixed (char* ptr = rented)
                {
                    status = getter((uint)rented.Length, ptr, &needed);
                    return status >= 0 && needed != 0 && needed <= (uint)rented.Length
                        ? ReadNullTerminatedString(rented.AsSpan(0, (int)needed))
                        : null;
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }

        public unsafe delegate int DacStringGetter(uint count, char* buffer, uint* needed);
    }
}
