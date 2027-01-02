// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace DualRuntimes;

internal static class Program
{
    [DllImport("DesktopClrHost.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern int InitializeDesktopClrHost(
        string assemblyPath,
        string className,
        string functionName,
        string argument);

    private static int Main()
    {
        string readyEventName = "SOS-DualRuntimes-" + Guid.NewGuid().ToString("N");
        using EventWaitHandle ready = new(false, EventResetMode.ManualReset, readyEventName);

        Thread desktopThread = new(() =>
        {
            int hr = InitializeDesktopClrHost(
                Path.Combine(AppContext.BaseDirectory, "DesktopTestApp.dll"),
                "DesktopTestApp.TestClass",
                "Park",
                readyEventName);
            if (hr < 0)
                throw new InvalidOperationException($"Failed to initialize the desktop CLR: 0x{hr:x8}");
        })
        {
            IsBackground = true,
            Name = "Desktop CLR host"
        };
        desktopThread.Start();

        if (!ready.WaitOne(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("The desktop CLR did not park in DesktopTestApp.TestClass.");

        AtReady();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AtReady() => TestHarness.Stop("ready");
}
