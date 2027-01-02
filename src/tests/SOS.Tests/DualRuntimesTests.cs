// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Verifies runtime selection and SOS data access in a process that hosts both CoreCLR and the desktop
/// .NET Framework CLR. The target parks a .NET Framework worker in a known managed method before taking
/// the dump, so no timing, pipe, HTTP server, or current-thread assumptions are involved.
/// </summary>
public sealed class DualRuntimesTests
{
    public static TheoryData<TestConfig> Matrix =>
        TestConfig.BuildMatrix([TargetCatalog.DualRuntimes], Flavor.Core);

    [WindowsTheory(SkipTestWithoutData = true)]
    [MemberData(nameof(Matrix))]
    public async Task Runtimes_SwitchesBetweenCoreAndDesktop(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput allRuntimes = target.Sos("runtimes --all");
        allRuntimes.AssertContains(".NET Core");
        allRuntimes.AssertContains(".NET Framework");

        SosOutput coreStack = target.Sos("clrstack -all");
        coreStack.AssertContains("DualRuntimes.Program.AtReady");
        coreStack.AssertContains("DualRuntimes.Program.Main");
        Assert.DoesNotContain("DesktopTestApp.TestClass.ParkLevel2", coreStack.Text, StringComparison.Ordinal);

        target.Sos("runtimes -netfx").AssertContains("Switched to desktop .NET Framework runtime successfully");
        try
        {
            if (config.Dac == Dac.CDac)
            {
                target.Sos("clrstack -all").AssertContains("Unable to acquire ISOSDacInterface");
                return;
            }

            SosOutput stack = target.Sos("clrstack -all");
            stack.AssertContains("DesktopTestApp.TestClass.ParkLevel2");
            stack.AssertContains("DesktopTestApp.TestClass.ParkLevel1");
            stack.AssertContains("DesktopTestApp.TestClass.Park");
            Assert.DoesNotContain("DualRuntimes.Program.AtReady", stack.Text, StringComparison.Ordinal);

            Assert.NotEmpty(target.Sos("clrthreads").AsThreadsTable());
            target.Sos("dumpheap -stat").AssertContains("Statistics:");
            target.Sos("runtimes").AssertContains(".NET Framework");
        }
        finally
        {
            target.Sos("runtimes -netcore").AssertContains("Switched to .NET Core runtime successfully");
        }
    }
}
