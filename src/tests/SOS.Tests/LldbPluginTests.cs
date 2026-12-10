// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Ported coverage from the legacy <c>lldbplugin.tests</c> Python suite for direct top-level LLDB plugin
/// commands registered by <c>libsosplugin</c> (invoked without the <c>sos </c> prefix).
/// </summary>
public sealed class LldbPluginTests
{
    public static TheoryData<TestConfig> Matrix =>
        TestConfig.BuildMatrix([TargetCatalog.Scenarios], Flavor.Core, Host.Lldb);

    [SosTheory(SkipTestWithoutData = true)]
    [MemberData(nameof(Matrix))]
    public async Task LldbPlugin_DirectCommandsSucceed(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopHeap);
        using IDisposable session = target.AcquireDebuggerSession();

        target.Execute("sos").AssertContains("SOS");
        SosOutput help = target.Execute("soshelp");
        help.AssertContains("clrstack");
        help.AssertContains("dumpheap");

        // Native AddCommand registrations.
        target.Execute("eeversion").AssertContains("SOS Version:");
        target.Execute("clrthreads").AssertContains("ThreadCount:");
        target.Execute("clrstack -all").AssertContains("OS Thread Id:");

        // Managed AddManagedCommand registrations.
        target.Execute("dumpheap -stat").AssertContains("Statistics:");
        target.Execute("eeheap -gc").AssertContains("Number of GC Heaps:");
        target.Execute("clrmodules").AssertContains("SosHarnessScenarios");
    }
}
