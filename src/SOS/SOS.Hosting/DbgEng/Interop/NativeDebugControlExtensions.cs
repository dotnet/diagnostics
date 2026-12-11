// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using static SOS.Hosting.Interop.ComStringHelpers;

namespace SOS.Hosting.DbgEng.Interop;

public static unsafe class NativeDebugControlExtensions
{
    public static bool TryDisassemble(this INativeDebugControl control, ulong offset, DEBUG_DISASM flags, [NotNullWhen(true)] out string? disassembly, out ulong endOffset)
    {
        ulong end = offset;
        disassembly = ReadComUtf8String((count, buffer, needed) =>
        {
            int hr = control.Disassemble(offset, flags, (IntPtr)buffer, count, out uint size, out end);
            *needed = hr >= 0 ? size : 0;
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

    public static int GetLastEventThreadIndex(this INativeDebugControl control, out uint threadIndex)
    {
        uint eventType = 0;
        uint processId = 0;
        uint index = uint.MaxValue;
        int hr = control.GetLastEventInformation(&eventType, &processId, &index, null, 0, null, null, 0, null);
        threadIndex = index;
        return hr;
    }
}
