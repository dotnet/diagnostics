// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Diagnostics.CodeAnalysis;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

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

    public static bool TryGetModuleNameWide(this INativeDebugSymbols3 symbols, DEBUG_MODNAME which, uint index, ulong baseAddress, [NotNullWhen(true)] out string? name)
    {
        name = ReadComString((count, buffer, needed) =>
        {
            uint size = 0;
            int hr = symbols.GetModuleNameStringWide(which, index, baseAddress, buffer, count, &size);
            *needed = hr >= 0 ? size : 0;
            return hr;
        });
        return !string.IsNullOrEmpty(name);
    }

    public static bool TryGetModuleName(this INativeDebugSymbols symbols, uint index, ulong baseAddress, [NotNullWhen(true)] out string? name)
    {
        name = ReadComUtf8String((count, buffer, needed) =>
        {
            uint size = 0;
            int hr = symbols.GetModuleNames(index, baseAddress, null, 0, null, buffer, count, &size, null, 0, null);
            *needed = hr >= 0 ? size : 0;
            return hr;
        });
        return !string.IsNullOrEmpty(name);
    }
}
