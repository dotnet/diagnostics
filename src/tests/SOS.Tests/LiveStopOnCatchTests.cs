// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Live debugging: arms <c>stoponcatch</c> before a managed exception is caught and verifies that
/// execution breaks at the catch handler for the caught exception.
/// </summary>
public sealed class LiveStopOnCatchTests
{
    public static TheoryData<TestConfig> Matrix => TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.AllValid, Host.AllValid, Liveness.Live);

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task StopOnCatch_BreaksAtCatchHandler(TestConfig config)
    {
        Assert.Equal(Liveness.Live, config.Liveness);

        using LiveTarget target = (LiveTarget)await Targets.GetTargetAsync(config);

        SosOutput armOutput = target.Sos("stoponcatch");
        armOutput.AssertContains("Debuggee will break the next time a managed exception is caught during execution");

        target.RunToBreakpoint();

        SosRow topFrame = target.Clrstack().First(row => !row["InternalFrame"].AsBoolean());
        Assert.Contains("NestedExceptionTest.Program.Main", topFrame["Function"].Value, StringComparison.Ordinal);

        // Prove we stopped at the catch handler (via the one-shot breakpoint) rather than at the CLRN
        // catch-enter event, where the managed IP would still be in the try clause.
        ulong ip = topFrame["IP"].AsUInt64(Sos.Addr);
        EhInfoResult eh = target.EhInfo(ip);
        Assert.Contains(
            eh.Clauses,
            clause => clause.Kind.Contains("TYPED", StringComparison.Ordinal) && ip >= clause.HandlerStart && ip < clause.HandlerEnd);

        SosOutput pe = target.Sos("pe");
        pe.AssertContains("System.FormatException");
        pe.AssertContains("Bad format exception, inner");
    }
}
