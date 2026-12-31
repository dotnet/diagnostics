// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;
using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

public sealed class ComWrapperTests
{
    public static TheoryData<TestConfig> BuiltInComMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.ComWrappers], Flavor.Core | Flavor.Framework, Host.Cdb);

    // Heap dumps can omit the native state needed by the DAC to inspect ComWrappers.
    public static TheoryData<TestConfig> ComWrappersMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.ComWrappers], Flavor.Core, Host.Cdb | Host.Lldb, liveness: Liveness.Live);

    [WindowsTheory]
    [MemberData(nameof(BuiltInComMatrix))]
    public async Task DumpCcwAndRcw_ReportBuiltInComWrappers(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        ulong ccwObject = target.FindUniqueObject("ComWrapperTest+BuiltInCcwObject");
        ulong ccw = target.Sos($"dumpobj {ccwObject:x}")["CCW"].AsUInt64(Sos.Addr);
        SosOutput ccwOutput = target.Sos($"dumpccw {ccw:x}");
        Assert.Equal(ccwObject, ccwOutput["Managed object"].AsUInt64(Sos.Addr));
        ccwOutput.AssertContains("RefCounted Handle:").AssertContains("(STRONG)").AssertContains("COM interface pointers:");
        Assert.DoesNotContain("ComWrappers CCW found", ccwOutput.Text);
        string interfaceRow = Assert.Single(ccwOutput.Lines, line => line.EndsWith(" ComWrapperTest+BuiltInCcwObject", StringComparison.Ordinal));
        string interfacePointer = interfaceRow.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        SosOutput ccwByInterface = target.Sos($"dumpccw {interfacePointer}");
        Assert.Equal(ccw, ccwByInterface["CCW"].AsUInt64(Sos.Addr));
        Assert.Equal(ccwObject, ccwByInterface["Managed object"].AsUInt64(Sos.Addr));

        (ulong rcwObject, ulong rcw) = GetBuiltInRcw(target);
        SosOutput rcwOutput = target.Sos($"dumprcw {rcw:x}");
        Assert.Equal(rcwObject, rcwOutput["Managed object"].AsUInt64(Sos.Addr));
        rcwOutput.AssertContains("IUnknown V-table pointer").AssertContains("COM interface pointers:").AssertContains("ComWrapperTest+IGlobalInterfaceTable");
        Assert.DoesNotContain("ComWrappers RCW found", rcwOutput.Text);

        target.Execute($"r @$t0 = 0x{rcw:x}");
        Assert.Equal(rcwOutput.Text, target.Sos("dumprcw /d @$t0").Text);
        Assert.Equal(ccwOutput.Text, target.Sos($"dumpccw /d {ccw:x}").Text);
        target.Sos("dumpccw").AssertContains("Missing CCW address");
        target.Sos("dumprcw").AssertContains("Missing RCW address");
        target.Sos("dumpccw 0").AssertContains("Invalid CCW 0");
        target.Sos("dumprcw 0").AssertContains("Invalid RCW 0");
    }

    [SosTheory]
    [MemberData(nameof(ComWrappersMatrix))]
    public async Task DumpCcwAndRcw_ReportComWrappers(TestConfig config)
    {
        SOSTestSkips.SkipNet11LegacyDacComWrappers(config);

        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        ulong ccwObject = target.FindUniqueObject("ComWrapperTest+CustomCcwObject");
        SosOutput obj = target.Sos($"dumpobj {ccwObject:x}");
        int wrapperHeader = Array.FindIndex(obj.Lines.ToArray(), line => line.Trim() == "ComWrappers CCWs:");
        Assert.True(wrapperHeader >= 0, obj.Text);
        ulong ccw = Convert.ToUInt64(obj.Lines[wrapperHeader + 1].Trim(), 16);
        SosOutput ccwOutput = target.Sos($"dumpccw {ccw:x}");
        ccwOutput.AssertContains("ComWrappers CCW found");
        Assert.Equal(ccwObject, ccwOutput["Managed object"].AsUInt64(Sos.Addr));
        Assert.DoesNotContain("COM interface pointers:", ccwOutput.Text);

        ulong rcwObject = target.FindUniqueObject("ComWrapperTest+CustomRcwObject");
        ulong rcw = target.Sos($"dumpobj {rcwObject:x}")["ComWrappers RCW"].AsUInt64(Sos.Addr);
        SosOutput rcwOutput = target.Sos($"dumprcw {rcw:x}");
        rcwOutput.AssertContains("ComWrappers RCW found");
        Assert.DoesNotContain("COM interface pointers:", rcwOutput.Text);

        if (config.Host == Host.Lldb)
        {
            Assert.Equal(ccwOutput.Text, target.Execute($"dumpccw {ccw:x}").Text);
            Assert.Equal(rcwOutput.Text, target.Execute($"dumprcw {rcw:x}").Text);
        }

        ulong identity = rcwOutput["Identity"].AsUInt64(Sos.Addr);
        Assert.NotEqual(0UL, identity);
        if (OperatingSystem.IsWindows())
        {
            // On Windows the fixture wraps the same native object using both COM systems.
            (_, ulong builtInRcw) = GetBuiltInRcw(target);
            Assert.Equal(target.Sos($"dumprcw {builtInRcw:x}")["IUnknown pointer"].AsUInt64(Sos.Addr), identity);
        }
        else
        {
            Assert.Equal(ccw, identity);
            target.Sos("dumpccw 1").AssertContains("Only ComWrappers CCWs are supported on non-Windows targets");
            target.Sos("dumprcw 1").AssertContains("Only ComWrappers RCWs are supported on non-Windows targets");
        }
    }

    [WindowsTheory]
    [MemberData(nameof(BuiltInComMatrix))]
    public async Task RcwCleanupList_UsesDefaultListOnlyWhenAddressIsOmitted(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput output = target.Sos("rcwcleanuplist");
        output.AssertContains("Free-Threaded Interfaces to be released: 0")
            .AssertContains("MTA Interfaces to be released: 0")
            .AssertContains("STA Interfaces to be released: 0");
        Assert.DoesNotContain("RCW) to be cleaned:", output.Text);

        target.Sos("rcwcleanuplist 0").AssertContains("Invalid parameter 0");
        target.Sos("rcwcleanuplist 1").AssertContains("An error occurred while traversing the cleanup list.");
        target.Execute("r @$t0 = 0");
        target.Sos("rcwcleanuplist @$t0").AssertContains("Invalid parameter @$t0");
        target.Sos("rcwcleanuplist @$t0 + 1").AssertContains("An error occurred while traversing the cleanup list.");
    }

    private static (ulong ManagedObject, ulong Wrapper) GetBuiltInRcw(Target target)
    {
        ulong fixture = target.FindUniqueObject("ComWrapperTest");
        SosOutput fixtureObject = target.Sos($"dumpobj {fixture:x}");
        string rcwField = Assert.Single(fixtureObject.Lines, line => line.EndsWith(" _builtInRcw", StringComparison.Ordinal));
        string rcwObject = Regex.Split(rcwField.Trim(), @"\s+")[^2];
        ulong rcw = target.Sos($"dumpobj {rcwObject}")["RCW"].AsUInt64(Sos.Addr);
        return (Convert.ToUInt64(rcwObject, 16), rcw);
    }
}
