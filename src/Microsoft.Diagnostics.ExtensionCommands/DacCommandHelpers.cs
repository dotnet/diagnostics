// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal static class DacCommandHelpers
{
    public static string FormatDacAddress(ClrDataAddress address, int pointerSize, bool upperCase = false) => ToTargetAddress(address, pointerSize).ToString(
        pointerSize == 4 ? (upperCase ? "X8" : "x8") : (upperCase ? "X16" : "x16"));

    public static void WriteDacAddressLink(IConsoleService console, ClrDataAddress address, int pointerSize, string command, bool forceDml)
    {
        string value = FormatDacAddress(address, pointerSize);
        console.WriteDmlExec(value, address != 0 ? $"!{command} /d {value}" : null, forceDml);
    }

    public static string ReadNullTerminatedString(ReadOnlySpan<char> buffer) =>
        ComStringHelpers.ReadNullTerminatedString(buffer);

    public static unsafe string? ReadDacString(ComStringGetter getter) =>
        ReadComString(getter);
}
