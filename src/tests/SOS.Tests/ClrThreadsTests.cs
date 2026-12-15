// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// clrthreads across the full host × target × flavor matrix, with the assertion inline.
/// Demonstrates the cross-product MemberData shape and shared-dump reuse. This works uniformly
/// (including desktop .NET Framework under cdb) because the cdb host unloads any SOS cdb
/// auto-loaded and forces OUR modern SOS - which exposes <c>clrthreads</c> on every flavor.
/// (If we let cdb's auto-loaded desktop Framework SOS answer, it would only expose <c>threads</c>.)
/// </summary>
public sealed class ClrThreadsTests
{
    public static TheoryData<TestConfig> ApartmentMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.ThreadApartment]);

    public static TheoryData<TestConfig> WindowsExportMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.Core, Host.Cdb);

    [WindowsTheory]
    [MemberData(nameof(WindowsExportMatrix))]
    public async Task ClrThreads_WindowsExports(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        string[] expected = target.Sos("clrthreads -live").AsThreadsTable().Select(row => row["ThreadOBJ"].Value).ToArray();
        Assert.NotEmpty(expected);
        foreach (string name in new[] { "Threads", "t", "threads", "clrthreads" })
        {
            SosTable actual = target.Execute($"!sos.{name} -live").AsThreadsTable();
            Assert.Equal(expected, actual.Select(row => row["ThreadOBJ"].Value));
        }
    }

    public static TheoryData<TestConfig> SpecialThreadsMatrix { get; } =
        OperatingSystem.IsWindows()
            ? TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.Core | Flavor.Framework, Host.Cdb,
                dumpKind: DumpKind.Heap | DumpKind.Mini)
            : TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.Core, Host.Lldb);

    [SosTheory]
    [MemberData(nameof(SpecialThreadsMatrix))]
    public async Task ClrThreads_ReportsSpecialThreads(TestConfig config)
    {
        SOSTestSkips.SkipClrThreadsSpecialTls(config);

        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        if (!OperatingSystem.IsWindows())
        {
            SosOutput unsupported = target.Sos("clrthreads -special")
                .AssertContains("ThreadCount:")
                .AssertContains("Special thread information is only supported on Windows targets.");
            Assert.DoesNotContain("Special thread type", unsupported.Text);
            return;
        }

        if (config.DumpKind == DumpKind.Mini)
        {
            target.Sos("minidumpmode 1");
            try
            {
                SosOutput mini = target.Sos("clrthreads -special")
                    .AssertContains("ThreadCount:")
                    .AssertContains("Special thread information is not available in mini dumps.");
                Assert.DoesNotContain("Special thread type", mini.Text);
            }
            finally
            {
                target.Sos("minidumpmode 0");
            }
            return;
        }

        SosTable threads = target.Sos("clrthreads").AsThreadsTable();
        SosOutput special = target.Sos("clrthreads -special");
        special.AssertContains("ThreadCount:").AssertContains("OSID Special thread type");
        string helper = Assert.Single(special.Lines, line => line.TrimEnd().EndsWith(" DbgHelper", StringComparison.Ordinal));
        uint helperId = Convert.ToUInt32(helper.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], 16);
        Assert.DoesNotContain(threads, row => row["OSID"].AsUInt32(Sos.Hex) == helperId);
    }

    [WindowsTheory]
    [MemberData(nameof(ApartmentMatrix))]
    public async Task ClrThreads_ReportsApartmentStates(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosTable threads = target.Sos("clrthreads").AsThreadsTable();
        IReadOnlyList<TargetExtensions.ThreadStack> stacks = target.ClrstackAllThreads();
        AssertWorkerApartment("ThreadApartment.StaWorker()", "STA");
        AssertWorkerApartment("ThreadApartment.MtaWorker()", "MTA");

        void AssertWorkerApartment(string method, string apartment)
        {
            TargetExtensions.ThreadStack stack = Assert.Single(stacks, thread => thread.Frames.Any(frame => frame.Function.Contains(method, StringComparison.Ordinal)));
            uint osThreadId = Convert.ToUInt32(stack.OsThreadId, 16);
            SosRow thread = Assert.Single(threads, row => row["OSID"].AsUInt32(Sos.Hex) == osThreadId);
            Assert.Equal(apartment, thread["Apt"].Value);
        }
    }

    /// <summary>
    /// A matrix of all combinations of hosts, targets, and flavors.
    /// Hosts.DumpHosts = [cdb, dotnet-dump] || [lldb, dotnet-dump]
    /// Targets = debuggee targets to test
    /// Flavors = e.g. [Flavor.Core, Flavor.SingleFile, Flavor.Framework]
    /// </summary>
    public static TheoryData<TestConfig> Matrix { get; }
                    // Live opt-in: !clrthreads enumerates the live thread list, so this base test runs
                    // dump AND live as the representative live-thread-enumeration check.
                    = TestConfig.BuildMatrix(
                        [TargetCatalog.NestedException, TargetCatalog.Scenarios],
                        liveness: Liveness.AllValid,
                        dumpKind: DumpKind.All);

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task ClrThreads_ReportsThreadCount(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput clrthreads = target.Sos("clrthreads");

        clrthreads["ThreadCount"].AssertValid(Sos.Dec);
        Assert.NotEqual(0u, clrthreads["ThreadCount"].AsUInt32(Sos.Dec));
        clrthreads["UnstartedThread"].AssertValid(Sos.Dec);
        clrthreads["BackgroundThread"].AssertValid(Sos.Dec);
        clrthreads["PendingThread"].AssertValid(Sos.Dec);
        clrthreads["DeadThread"].AssertValid(Sos.Dec);

        SosTable table = clrthreads.AsThreadsTable();
        Assert.NotEmpty(table);

        // The structured ThreadCount field equals the number of rows the table parsed (ties the
        // summary field to the per-thread rows).
        Assert.Equal(clrthreads["ThreadCount"].AsInt32(Sos.Dec), table.Length);

        // Every fixed column sliced into the right shape — proof the two-line "Lock Count" header and
        // the column alignment were handled. A misaligned column would put a non-address in ThreadOBJ,
        // or something other than the two GC modes / known apartment states in their columns.
        table.AssertAll(row => Sos.Addr.Matches(row["ThreadOBJ"]), "ThreadOBJ is an address");
        table.AssertAll(row => Sos.Dec.Matches(row["ID"]), "ID is decimal");
        table.AssertAll(row => Sos.Hex.Matches(row["OSID"]), "OSID is hexadecimal");
        table.AssertAll(row => Sos.Hex.Matches(row["State"]), "State is hexadecimal");
        table.AssertAll(row => row["GC Mode"] == "Preemptive" || row["GC Mode"] == "Cooperative", "GC Mode is Preemptive or Cooperative");
        table.AssertAll(row => row["Apt"].Value is "MTA" or "STA" or "NTA" or "Ukn", "Apt is a known apartment state");

        // The trailing free-form Exception column parses: every managed process has a finalizer thread,
        // tagged "(Finalizer)" there.
        table.AssertContainsRow(row => row["Exception"].Contains("Finalizer"), "the (Finalizer) thread is tagged in the Exception column");

        SosTable live = target.Sos("clrthreads -live").AsThreadsTable();
        Assert.Equal(table.Where(row => row["DBG"].Value != "XXXX").Select(row => row["ThreadOBJ"].Value),
            live.Select(row => row["ThreadOBJ"].Value));

        SosTable dml = target.Sos("clrthreads /d").AsThreadsTable();
        Assert.Equal(table.Length, dml.Length);
    }
}
