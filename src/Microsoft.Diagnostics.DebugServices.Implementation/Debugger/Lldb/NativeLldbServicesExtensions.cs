// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

public static unsafe class NativeLldbServicesExtensions
{
    public static bool TryDisassemble(this INativeLldbServices lldbServices, ulong offset, uint flags, [NotNullWhen(true)] out string? disassembly, out ulong endOffset)
    {
        ulong end = offset;
        disassembly = ReadComUtf8String((count, buffer, needed) =>
        {
            // Bug in LldbDebuggerServices::Disassemble: it writes the machine instruction byte length
            // into disassemblySize instead of the formatted string length, so pass the full
            // buffer capacity and let ReadComUtf8String scan to the null terminator.
            int hr = lldbServices.Disassemble(offset, flags, (IntPtr)buffer, count, out _, out end);
            *needed = hr >= 0 ? count : 0;
            return hr;
        });
        if (disassembly is not null)
        {
            endOffset = end;
            return true;
        }

        endOffset = offset;
        return false;
    }

    public static bool TryGetNameByOffset(this INativeLldbServices lldbServices, ulong offset, [NotNullWhen(true)] out string? name, out ulong displacement)
    {
        ulong disp = 0;
        name = ReadComUtf8String((count, buffer, needed) =>
        {
            int hr = lldbServices.GetNameByOffset(offset, buffer, count, out uint size, out disp);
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

    public static bool TryGetNameByOffset(this INativeLldbServices lldbServices, ulong offset, [NotNullWhen(true)] out string? name) =>
        lldbServices.TryGetNameByOffset(offset, out name, out _);
}
