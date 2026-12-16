// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

public static class DebuggerTargetExtensions
{
    private const uint DebugOutCtlNotLogged = 0x3;
    private const ulong ArmThumbBit = 1;

    public static void SetBreakpoint(this ITarget target, ulong address)
    {
        ArgumentNullException.ThrowIfNull(target);
        ulong sanitized = SanitizeBreakpointAddress(target, address);
        string command = target.Host.HostType switch
        {
            HostType.DbgEng => $"bp 0x{sanitized:x}",
            HostType.Lldb => $"breakpoint set --address 0x{sanitized:x}{GetLldbJitBreakpointOptions()}",
            _ => throw new DiagnosticsException("Setting breakpoints requires a live DbgEng or LLDB target.")
        };
        target.ExecuteDebuggerCommand(command);
    }

    public static void SetOneShotBreakpoint(this ITarget target, ulong address)
    {
        ArgumentNullException.ThrowIfNull(target);
        ulong sanitized = SanitizeBreakpointAddress(target, address);
        string command = target.Host.HostType switch
        {
            HostType.DbgEng => $"bp /1 0x{sanitized:x}",
            HostType.Lldb => $"breakpoint set --one-shot true --address 0x{sanitized:x}{GetLldbJitBreakpointOptions()}",
            _ => throw new DiagnosticsException("Setting breakpoints requires a live DbgEng or LLDB target.")
        };
        target.ExecuteDebuggerCommand(command);
    }

    private static ulong SanitizeBreakpointAddress(ITarget target, ulong address)
    {
        // On ARM, the debugger requires breakpoint addresses to be sanitized:
        // LLDB expects the Thumb code bit set, while DbgEng expects it cleared.
        if (target.Architecture == Architecture.Arm)
        {
            return target.Host.HostType == HostType.Lldb ? address | ArmThumbBit : address & ~ArmThumbBit;
        }
        return address;
    }

    private static string GetLldbJitBreakpointOptions() =>
        Environment.GetEnvironmentVariable("SOS_LLDB_HARDWARE_JIT_BREAKPOINTS") == "1" ? " --hardware" : string.Empty;

    public static unsafe void ExecuteDebuggerCommand(this ITarget target, string command)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        byte[] bytes = Encoding.UTF8.GetBytes(command + "\0");
        int hr;
        if (target.Host.HostType == HostType.DbgEng)
        {
            INativeDebugControl control = target.Services.GetService<INativeDebugControl>()
                ?? throw new DiagnosticsException("Debugger command execution requires an active DbgEng target.");
            fixed (byte* ptr = bytes)
            {
                hr = control.Execute(DEBUG_OUTCTL.NOT_LOGGED, ptr, DEBUG_EXECUTE.DEFAULT);
            }
        }
        else if (target.Host.HostType == HostType.Lldb)
        {
            INativeLldbServices lldb = target.Services.GetService<INativeLldbServices>()
                ?? throw new DiagnosticsException("Debugger command execution requires an active LLDB target.");
            fixed (byte* ptr = bytes)
            {
                hr = lldb.Execute(DebugOutCtlNotLogged, ptr, 0);
            }
        }
        else
        {
            throw new DiagnosticsException("Debugger command execution requires a live DbgEng or LLDB target.");
        }

        if (hr < 0)
        {
            throw new DiagnosticsException($"Debugger command failed ({hr:X8}): {command}");
        }
    }
}
