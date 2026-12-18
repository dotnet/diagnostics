// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

public sealed class ComStateTests
{
    public static TheoryData<TestConfig> HeapMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.ThreadApartment], Flavor.Core, Host.Cdb);

    [WindowsTheory]
    [MemberData(nameof(HeapMatrix))]
    public async Task ComState_ReportsDebuggerThreadsAndApartments(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        string debuggerThreads = target.Execute("~").Text;
        SosOutput comState = target.Sos("comstate").AssertContains("APTId CallerTID");
        Assert.Equal(debuggerThreads, target.Execute("~").Text);
        Assert.Equal(comState.Text, target.Execute("!sos.COMState").Text);
        Assert.Equal(comState.Text, target.Execute("!sos.comstate").Text);

        string[][] rows = comState.Lines
            .Where(line => Regex.IsMatch(line, @"^\s*\d+\s"))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        uint[] debuggerThreadIds = Regex.Matches(debuggerThreads, @"(?im)^.{2}\s*\d+\s+Id:\s+[0-9a-f]+\.([0-9a-f]+)")
            .Select(match => Convert.ToUInt32(match.Groups[1].Value, 16))
            .ToArray();
        Assert.NotEmpty(debuggerThreadIds);
        Assert.Equal(debuggerThreadIds, rows.Select(row => Convert.ToUInt32(row[1], 16)));
        Assert.Contains(rows, row => row.Length == 4 && row[3] == "Ukn");
        HashSet<uint> managedThreadIds = target.Sos("clrthreads").AsThreadsTable().Select(row => row["OSID"].AsUInt32(Sos.Hex)).ToHashSet();
        Assert.Contains(debuggerThreadIds, id => !managedThreadIds.Contains(id));

        IReadOnlyList<TargetExtensions.ThreadStack> stacks = target.ClrstackAllThreads();
        AssertWorkerApartment("ThreadApartment.StaWorker()", "STA");
        AssertWorkerApartment("ThreadApartment.MtaWorker()", "MTA");

        void AssertWorkerApartment(string method, string apartment)
        {
            TargetExtensions.ThreadStack stack = Assert.Single(stacks, thread => thread.Frames.Any(frame => frame.Function.Contains(method, StringComparison.Ordinal)));
            uint id = Convert.ToUInt32(stack.OsThreadId, 16);
            string[] row = Assert.Single(rows, row => Convert.ToUInt32(row[1], 16) == id);
            Assert.Equal(7, row.Length);
            Assert.Equal(apartment, row[3]);
            Assert.NotEqual(0UL, Convert.ToUInt64(row[2], 16));
            Assert.NotEqual(0UL, Convert.ToUInt64(row[6], 16));
        }
    }
}
