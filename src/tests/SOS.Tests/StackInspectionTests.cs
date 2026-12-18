// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Stack inspection commands from the legacy <c>.script</c> suite: <c>!dumpstackobjects</c>/<c>!dso</c> and
/// <c>!parallelstacks</c> (both hosts), and <c>!dumpstack</c>/<c>!eestack</c> (the native+managed stack
/// stack scan, exercised under dbgeng and LLDB). Anchored at the args/locals stop, where <c>ArgsLocalsMethod</c> has uniquely-typed
/// argument and local objects on the stack.
/// </summary>
public sealed class StackInspectionTests
{
    // Live opt-in: !dso (dumpstackobjects) scans a live thread's stack memory for object references, so
    // DumpStackObjects_ListsStackRoots runs dump AND live; the other stack commands here stay dump-only.
    public static TheoryData<TestConfig> Matrix =>
        TestMatrices.CurrentThreadCommands([TargetCatalog.Scenarios], Liveness.AllValid);
    public static TheoryData<TestConfig> StackScanMatrix => TestMatrices.FullDumpOnCoreVersions([TargetCatalog.Scenarios], CoreVersion.Net8 | CoreVersion.Net9 | CoreVersion.Net10, Flavor.AllValid, Host.Cdb | Host.Lldb);
    public static TheoryData<TestConfig> DotnetDumpMatrix => TestConfig.BuildMatrix([TargetCatalog.Scenarios], Flavor.AllValid, Host.DotnetDump);

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task DumpStackObjects_ListsStackRoots(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopArgsLocals);
        using IDisposable session = target.AcquireDebuggerSession();

        // The argument and local marker objects of ArgsLocalsMethod are live on the current thread's stack.
        ulong arg = target.FindUniqueObject("ArgUniqueMarker");
        ulong local = target.FindUniqueObject("LocalUniqueMarker");

        SosOutput dso = target.Sos("dumpstackobjects");
        dso.AssertContains("ArgUniqueMarker");
        dso.AssertContains("LocalUniqueMarker");
        Assert.Contains(arg.ToString("x"), dso.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(local.ToString("x"), dso.Text, StringComparison.OrdinalIgnoreCase);

        // dso is the documented alias and prints the same listing.
        target.Sos($"dso").AssertContains("LocalUniqueMarker");

        SosOutput verified = target.Sos("dumpstackobjects -verify");
        verified.AssertContains("ArgUniqueMarker");
        verified.AssertContains("LocalUniqueMarker");
        Assert.Contains(arg.ToString("x"), verified.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(local.ToString("x"), verified.Text, StringComparison.OrdinalIgnoreCase);
    }

    [SosTheory]
    [MemberData(nameof(DotnetDumpMatrix))]
    public async Task ParallelStacks_GroupsThreadsByCallStack(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopArgsLocals);

        // parallelstacks is a managed extension command that only the dotnet-dump host exports.
        SosOutput ps = target.Sos("parallelstacks");
        ps.AssertContains("SosHarnessScenarios.ArgsLocalsMethod");
        Assert.Matches(@"\d+ threads", ps.Text); // the "==> N threads with M roots" footer
    }

    [SosTheory]
    [MemberData(nameof(StackScanMatrix))]
    public async Task DumpStack_WalksNativeAndManagedFrames(TestConfig config)
    {
        SOSTestSkips.SkipMacOsArm64PreNet11LldbDump(config);
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopArgsLocals);

        SosOutput stack = target.Sos("dumpstack");
        stack.AssertContains("SosHarnessScenarios.ArgsLocalsMethod");
        stack.AssertContains("SosHarnessScenarios.Main()");

        SosOutput eeOnly = target.Sos("dumpstack -EE");
        eeOnly.AssertContains("SosHarnessScenarios.ArgsLocalsMethod");
        eeOnly.AssertContains("SosHarnessScenarios.Main()");
        Assert.DoesNotContain(", calling ", eeOnly.Text, StringComparison.Ordinal);

        SosOutput dml = target.Sos("dumpstack -EE /d");
        dml.AssertContains("SosHarnessScenarios.ArgsLocalsMethod");
        if (config.Host == Host.Lldb)
        {
            Assert.DoesNotContain("<exec cmd=", dml.Text, StringComparison.Ordinal);
        }
    }

    [SosTheory]
    [MemberData(nameof(StackScanMatrix))]
    public async Task EeStack_WalksAllThreads(TestConfig config)
    {
        SOSTestSkips.SkipMacOsArm64PreNet11LldbDump(config);
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopArgsLocals);

        SosOutput stack = target.Sos("eestack -EE");
        stack.AssertContains("Thread ");
        stack.AssertContains("SosHarnessScenarios.ArgsLocalsMethod");
        Assert.Equal(stack.Text, target.Sos("dumpstack -all -EE").Text);
    }
}
