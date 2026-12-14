// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers;

namespace SOS.Hosting.Interop;

public static unsafe class ComStringHelpers
{
    public const int StackStringCapacity = 512;

    public delegate int ComStringGetter(uint count, char* buffer, uint* needed);

    public static string? ReadComString(ComStringGetter getter)
    {
        char* buffer = stackalloc char[StackStringCapacity];
        uint needed = 0;
        int status = getter(StackStringCapacity, buffer, &needed);
        if (needed <= StackStringCapacity)
        {
            return status >= 0 && needed != 0
                ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)needed))
                : null;
        }

        return ReadComStringRented(needed, getter);
    }

    public static string? ReadComStringRented(uint needed, ComStringGetter getter)
    {
        if (needed > int.MaxValue)
        {
            return null;
        }

        char[] rented = ArrayPool<char>.Shared.Rent((int)needed);
        try
        {
            fixed (char* ptr = rented)
            {
                int status = getter((uint)rented.Length, ptr, &needed);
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

    public static string ReadNullTerminatedString(ReadOnlySpan<char> buffer)
    {
        int terminator = buffer.IndexOf('\0');
        return (terminator >= 0 ? buffer[..terminator] : buffer).ToString();
    }
}
