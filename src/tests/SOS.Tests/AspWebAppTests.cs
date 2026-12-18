// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Xunit;

namespace SOS.Tests;

public sealed class AspWebAppTests
{
    public static TheoryData<TestConfig> Matrix =>
        TestConfig.BuildMatrix([TargetCatalog.AspWebApp], Flavor.SingleFile);

    public static TheoryData<TestConfig> DotnetDumpMatrix =>
        TestConfig.BuildMatrix([TargetCatalog.AspWebApp], Flavor.SingleFile, Host.DotnetDump);

    [SosTheory(SkipTestWithoutData = true)]
    [MemberData(nameof(Matrix))]
    public async Task WebApp_ReportsAspNetCoreState(TestConfig config)
    {
        SOSTestSkips.SkipUnsupportedAspWebApp(config);
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        target.ClrModules().SingleByName(TargetCatalog.Get(TargetCatalog.AspWebApp).ModuleFor(config.Flavor));

        IReadOnlyList<TargetExtensions.ThreadStack> threads = target.ClrstackAllThreads();
        Assert.Contains(
            threads,
            thread => thread.Frames.Any(frame => frame.Function.Contains("AspWebApp.Startup.AtReady", StringComparison.Ordinal)));

        SosOutput clrthreads = target.Sos("clrthreads");
        clrthreads["ThreadCount"].AssertValid(Sos.Dec);
        Assert.NotEqual(0u, clrthreads["ThreadCount"].AsUInt32(Sos.Dec));

        target.Sos("dumpheap -stat").AssertContains("Statistics:");
        target.Sos("runtimes").AssertContains(".NET");
    }

    [SosTheory(SkipTestWithoutData = true)]
    [MemberData(nameof(Matrix))]
    public async Task WebApp_StackVariantsReportRequestFrame(TestConfig config)
    {
        SOSTestSkips.SkipUnsupportedAspWebApp(config);
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        TargetExtensions.ThreadStack mainThread = Assert.Single(
            target.ClrstackAllThreads(),
            thread => thread.Frames.Any(frame => frame.Function.Contains("AspWebApp.Program.Main", StringComparison.Ordinal)));
        target.SelectThread(Convert.ToUInt32(mainThread.OsThreadId, 16));

        SosTable current = target.Clrstack();
        current.AssertContainsRow(
            row => row["Function"].Value.Contains("AspWebApp.Program.Main", StringComparison.Ordinal),
            "the CoreCLR thread waiting for the ASP.NET request");

        target.Sos("clrstack -all").AssertContains("AspWebApp.Startup.AtReady");
        target.Sos("clrstack -f").AssertContains("AspWebApp.Program.Main");
        target.Sos("clrstack -a").AssertContains("AspWebApp.Program.Main");
        target.Sos("clrstack -r").AssertContains("AspWebApp.Program.Main");
        target.Sos("clrstack -i").AssertContains("AspWebApp.Program.Main");
    }

    [SosTheory(SkipTestWithoutData = true)]
    [MemberData(nameof(DotnetDumpMatrix))]
    public async Task WebApp_DotnetDumpCommandsReportAspNetCoreProcess(TestConfig config)
    {
        SOSTestSkips.SkipUnsupportedAspWebApp(config);
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        target.Sos("modules -v").AssertContains("AspWebApp");
        target.Sos("threads -v").AssertContains("0x");
        string stackPointerRegister = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X86 => "esp",
            Architecture.X64 => "rsp",
            Architecture.Arm or Architecture.Arm64 => "sp",
            _ => throw new PlatformNotSupportedException(),
        };
        target.Sos("registers").AssertContains(stackPointerRegister);
        target.Sos("parallelstacks").AssertContains("AspWebApp.Startup.AtReady");
        target.Sos("timerinfo").AssertContains("timers");

        // On .NET 11+, dumpasync emits its runtime-async warning via WriteLineWarning (captured on
        // dotnet-dump stdout, but routed to dbgeng's warning channel rather than normal output on cdb).
        SosOutput completed = target.Sos("dumpasync --completed");
        SosOutput stats = target.Sos("dumpasync --stats");
        if (config.CoreVersion >= CoreVersion.Net11)
        {
            Assert.Matches(@"Warning:.*runtime-async.*", completed.Text);
            Assert.Matches(@"Warning:.*runtime-async.*", stats.Text);
        }
        else
        {
            completed.AssertContains("STACK ");
            stats.AssertContains("Type");

            Match methodTable = Regex.Match(
                stats.Text,
                @"(?m)^\s*([0-9a-fA-F`]+)\s+\d+\s+\S");
            Assert.True(methodTable.Success, $"dumpasync --stats did not report a MethodTable:\n{stats.Text}");

            string mt = methodTable.Groups[1].Value;
            target.Sos($"dumpasync --methodtable {mt}").AssertContains("STACK ");
            SosOutput dumpMt = target.Sos($"dumpmt {mt}");
            Assert.DoesNotContain("is not a MethodTable", dumpMt.Text, StringComparison.OrdinalIgnoreCase);
            target.Sos("dumpasync --coalesce").AssertContains("STACKS ");
        }
    }
}
