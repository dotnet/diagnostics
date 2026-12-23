// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Interpreter frame stack-walk scenarios ported from the legacy <c>InterpreterStackTest.script</c> and
/// <c>InterpreterStackInterleavedTest.script</c>. Gated on <c>SOS_TEST_INTERPRETER=true</c> because they
/// require a CoreCLR build with <c>FEATURE_INTERPRETER</c> (Debug/Checked).
/// </summary>
public sealed class InterpreterStackTests
{
    public static TheoryData<TestConfig> StackMatrix { get; } =
        TestConfig.BuildMatrix(
            [TargetCatalog.InterpreterStack],
            Flavor.Core,
            liveness: Liveness.Dump,
            coreVersion: CoreVersion.All & ~(CoreVersion.Net8 | CoreVersion.Net9 | CoreVersion.Net10));

    public static TheoryData<TestConfig> InterleavedMatrix { get; } =
        TestConfig.BuildMatrix(
            [TargetCatalog.InterpreterStackInterleaved],
            Flavor.Core,
            liveness: Liveness.Dump,
            coreVersion: CoreVersion.All & ~(CoreVersion.Net8 | CoreVersion.Net9 | CoreVersion.Net10));

    [SosTheory]
    [MemberData(nameof(StackMatrix))]
    public async Task ClrStack_ReportsInterpretedFrames(TestConfig config)
    {
        SOSTestSkips.SkipUnlessInterpreterTestingEnabled();
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosOutput output = target.Sos("clrstack");
        AssertOrderedFrames(
            output,
            [
                "[InterpreterFrame:",
                "InterpreterStackTestApp.InterpTestMethodCrash",
                "InterpreterStackTestApp.InterpTestMethodRunNested",
                "InterpreterStackTestApp.Main",
            ]);
    }

    [SosTheory]
    [MemberData(nameof(InterleavedMatrix))]
    public async Task ClrStack_ReportsInterleavedInterpreterAndJitFrames(TestConfig config)
    {
        SOSTestSkips.SkipUnlessInterpreterTestingEnabled();
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosOutput output = target.Sos("clrstack");
        AssertOrderedFrames(
            output,
            [
                "[InterpreterFrame:",
                "InterpreterStackInterleavedTestApp.InterpTestMethodInner",
                "InterpreterStackInterleavedTest.Trampoline.JitTrampoline.Bounce",
                "[InterpreterFrame:",
                "InterpreterStackInterleavedTestApp.InterpTestMethodOuter",
                "InterpreterStackInterleavedTestApp.Main",
            ]);
    }

    private static void AssertOrderedFrames(SosOutput output, IReadOnlyList<string> expectedSubstrings)
    {
        int lineIndex = 0;
        foreach (string expected in expectedSubstrings)
        {
            bool found = false;
            while (lineIndex < output.Lines.Count)
            {
                string line = output.Lines[lineIndex++];
                if (line.Contains(expected, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }

            Assert.True(found, $"Expected frame containing '{expected}' in order in clrstack output:\n{output.Text}");
        }
    }
}
