// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Diagnostics.CodeAnalysis;
using SOS.Hosting.Interop;
using static SOS.Hosting.Interop.ComStringHelpers;

namespace SOS.Hosting.DbgEng.Interop;

public static unsafe class NativeDebugSymbolsExtensions
{
    public static bool TryGetNameByOffset(this INativeDebugSymbols symbols, ulong offset, [NotNullWhen(true)] out string? name, out ulong displacement)
    {
        ulong disp = 0;
        name = ReadComUtf8String((count, buffer, needed) =>
        {
            int hr = symbols.GetNameByOffset(offset, buffer, count, out uint size, out disp);
            *needed = hr >= 0 ? size : 0;
            return hr;
        });
        if (!string.IsNullOrEmpty(name))
        {
            displacement = disp;
            return true;
        }

        name = null;
        displacement = 0;
        return false;
    }

    public static bool TryGetNameByOffset(this INativeDebugSymbols symbols, ulong offset, [NotNullWhen(true)] out string? name) =>
        symbols.TryGetNameByOffset(offset, out name, out _);
}
