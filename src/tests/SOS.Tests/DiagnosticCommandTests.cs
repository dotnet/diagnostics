// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Text.RegularExpressions;
using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Diagnostic / status commands the legacy <c>.script</c> suite exercised: <c>!dumpgcdata</c>,
/// <c>!sosstatus</c>, the <c>!logopen</c>/<c>!logging</c>/<c>!logclose</c> logging controls, and
/// <c>!clrma</c> (the CLRMA managed-analysis provider that drives Watson / !analyze). These report or toggle
/// session state rather than inspect objects, so the assertions check the documented banners/state.
/// </summary>
public sealed class DiagnosticCommandTests
{
    public static TheoryData<TestConfig> Matrix => TestConfig.BuildMatrix([TargetCatalog.Scenarios]);
    public static TheoryData<TestConfig> DotnetDumpMatrix => TestConfig.BuildMatrix([TargetCatalog.Scenarios], Flavor.AllValid, Host.DotnetDump);
    public static TheoryData<TestConfig> DumpLogMatrix => TestConfig.BuildMatrix([TargetCatalog.StressLog], liveness: Liveness.AllValid);
    public static TheoryData<TestConfig> StressHistoryMatrix => TestConfig.BuildMatrix([TargetCatalog.StressLog]);
    public static TheoryData<TestConfig> GcCollectionMatrix => TestConfig.BuildMatrix(
        [TargetCatalog.DumpGcData],
        Flavor.Core,
        liveness: Liveness.AllValid,
        gcType: GcType.AllValid);

    // clrma drives the native CLRMA provider, which is only surfaced by the dbgeng (cdb) and managed
    // (dotnet-dump) hosts. The lldb SOS plugin never registered it (true of the legacy suite too — clrma
    // ran only under the dotnet-dump host there), so lldb is excluded from the matrix rather than skipped.
    public static TheoryData<TestConfig> ClrmaMatrix => TestConfig.BuildMatrix(
        [TargetCatalog.Scenarios],
        Flavor.AllValid,
        Host.Cdb | Host.DotnetDump);
    public static TheoryData<TestConfig> ClrmaExceptionMatrix =>
        TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.AllValid, Host.Cdb | Host.DotnetDump, dumpKind: DumpKind.All);
    public static TheoryData<TestConfig> WatsonBucketsMatrix =>
        TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.AllValid, Host.Cdb | Host.DotnetDump, dumpKind: DumpKind.All);

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task DumpGcData_ReportsGcStatistics(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopHeap);

        target.Sos("dumpgcdata").AssertContains("concurrent GCs");
    }

    [SosTheory]
    [MemberData(nameof(GcCollectionMatrix))]
    public async Task DumpGcData_ReportsInducedCompactionAfterCollection(TestConfig config)
    {
        SOSTestSkips.SkipDumpGcDataPerHeapStatistics(config);
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint("beforeCollection");
        int[] before = ReadInducedCompactionCounts(target.Sos("dumpgcdata"));

        target.GoToStopPoint("afterCollection");
        int[] after = ReadInducedCompactionCounts(target.Sos("dumpgcdata"));

        Assert.Equal(before.Length, after.Length);
        for (int heap = 0; heap < before.Length; heap++)
        {
            Assert.True(after[heap] > before[heap],
                $"Expected induced compacting GC count for heap {heap} to increase from {before[heap]}, got {after[heap]}.");
        }
    }

    private static int[] ReadInducedCompactionCounts(SosOutput output)
    {
        MatchCollection matches = Regex.Matches(output.Text, @"(?m)^\[M\]\s*induced compacting GC:\s*(\d+)\s*$");
        Assert.True(matches.Count > 0, $"Expected induced compacting GC data in dumpgcdata output:\n{output.Text}");
        return matches.Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
    }

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task SosStatus_ReportsTargetAndRuntime(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopHeap);

        SosOutput status = target.Sos("sosstatus");
        status.AssertContains("Target OS:");
        Assert.Contains(".NET", status.Text, StringComparison.Ordinal);
    }

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task Logging_ReportsState(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopHeap);

        // logging reports the internal-logging state (a native SOS command, both hosts).
        target.Sos("logging").AssertContains("Logging");
    }

    [SosTheory]
    [MemberData(nameof(DotnetDumpMatrix))]
    public async Task LogOpenClose_CyclesConsoleLog(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopHeap);

        // logopen/logclose are managed extension commands (the dbgeng host uses native .logopen instead).
        string logFile = Path.Combine(Path.GetTempPath(), $"soslog-{Guid.NewGuid():N}.txt");
        try
        {
            target.Sos($"logopen {logFile}").AssertContains("logging to");
            target.Sos("logclose");
        }
        finally
        {
            File.Delete(logFile);
        }
    }

    [SosTheory]
    [MemberData(nameof(DumpLogMatrix))]
    public async Task DumpLog_DumpsStressLog(TestConfig config)
    {
        SOSTestSkips.SkipDumpLog(config);

        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        string logFile = Path.Combine(Path.GetTempPath(), $"stresslog-{Guid.NewGuid():N}.txt");
        try
        {
            target.Sos($"dumplog \"{logFile}\"").AssertContains("SUCCESS: Stress log dumped");
            Assert.True(File.Exists(logFile), $"dumplog did not create '{logFile}'.");
        }
        finally
        {
            File.Delete(logFile);
        }
    }

    [SosTheory]
    [MemberData(nameof(StressHistoryMatrix))]
    public async Task HistCommands_InspectStressLog(TestConfig config)
    {
        SOSTestSkips.SkipDumpLog(config);

        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput init = target.Sos("histinit");
        init.AssertContains("SUCCESS: GCHist structures initialized");
        try
        {
            ulong sample = target.FirstObjectOfExactType("DotnetDumpCommands.Program+DumpSampleClass");

            target.Sos($"histobj {sample:x}").AssertContains("GCCount");
            target.Sos($"histobjfind {sample:x}").AssertContains("GCCount");
            target.Sos($"histroot {sample:x}").AssertContains("GCCount");
        }
        finally
        {
            target.Sos("histclear").AssertContains("Completed successfully.");
        }
    }

    [SosTheory]
    [MemberData(nameof(ClrmaMatrix))]
    public async Task Clrma_DrivesManagedAnalysis(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToStopPoint(TargetCatalog.StopHeap);

        // clrma drives the CLRMA provider (used by Watson / !analyze) and prints the managed thread analysis.
        SosOutput clrma = target.Sos("clrma");
        clrma.AssertContains("Managed analysis provider");
        clrma.AssertContains("OSThreadId:");
        clrma.AssertContains("SosHarnessScenarios.AtHeap");
        clrma.AssertContains(TargetCatalog.Get(config.Target).ModuleFor(config.Flavor).Replace(".dll", string.Empty, StringComparison.OrdinalIgnoreCase).Replace(".exe", string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    [SosTheory]
    [MemberData(nameof(ClrmaExceptionMatrix))]
    public async Task Clrma_ReportsCurrentExceptionChain(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosOutput clrma = target.Sos("clrma");
        clrma.AssertContains("Current exception:");
        Assert.Matches(@"Exception type:\s+System\.InvalidOperationException", clrma.Text);
        Assert.Matches(@"HResult:\s+80131509", clrma.Text);
        clrma.AssertContains("InnerException:");
        Assert.Matches(@"Exception type:\s+System\.FormatException", clrma.Text);
        Assert.Matches(@"HResult:\s+80131537", clrma.Text);
    }

    [SosTheory]
    [MemberData(nameof(WatsonBucketsMatrix))]
    public async Task WatsonBuckets_ReportsExceptionBuckets(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosOutput output = target.Sos("watsonbuckets");
        if (!OperatingSystem.IsWindows())
        {
            output.AssertContains("Command is only supported on Windows targets.");
            return;
        }

        // Mini dumps omit managed heap/exception metadata needed to populate Watson buckets, and
        // .NET 8 single-file dumps can lack the PE metadata required by DAC bucket resolution.
        bool expectBuckets = config.DumpKind is DumpKind.Heap or DumpKind.Full
            && !(config.Flavor == Flavor.SingleFile && config.CoreVersion == CoreVersion.Net8);
        if (expectBuckets)
        {
            output.AssertContains("Watson Bucket parameters:");
            output.AssertContains("b1: NestedExceptionTest");
            output.AssertContains("b9: System.InvalidOperationException");
        }
        else
        {
            Assert.True(
                output.Text.Contains("Watson Bucket parameters:", StringComparison.Ordinal) ||
                output.Text.Contains("Can't get Watson Buckets", StringComparison.Ordinal),
                $"Unexpected watsonbuckets output:\n{output.Text}");
        }
    }
}
