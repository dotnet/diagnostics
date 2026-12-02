// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Live debugging: the debuggee is launched, a <c>bpmd</c> breakpoint is set on an arbitrary method,
/// and the process is run to it — exercising the bpmd breakpoint mechanism itself (as opposed to the
/// snapshot tests, which reach their marker stop points through the shared stop-point system). A live
/// target is exclusive and advancing, so the test owns it (<c>using</c>) rather than sharing it.
/// </summary>
public sealed class LiveBpmdTests
{
    public static TheoryData<TestConfig> Matrix => TestConfig.BuildMatrix([TargetCatalog.DivZero], Flavor.AllValid, Host.AllValid, Liveness.Live);
    public static TheoryData<TestConfig> NoFutureModuleMatrix => TestConfig.BuildMatrix([TargetCatalog.Scenarios], Flavor.Core, Host.AllValid, Liveness.Live);

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task RawBpmd_BreaksOnArbitraryMethod(TestConfig config)
    {
        Assert.Equal(Liveness.Live, config.Liveness);

        using LiveTarget target = (LiveTarget)await Targets.GetTargetAsync(config);

        // Raw bpmd: set a breakpoint on an arbitrary method (one that is NOT a wired stop point), then
        // run to it. DivZero.C.F2 is reached early (Main -> F1 -> F2) and is not a marker method. The
        // managed module name is flavor-specific (desktop's is the EXE, .NET Core's the DLL) — ModuleFor
        // encapsulates that.
        string module = TargetCatalog.Get(TargetCatalog.DivZero).ModuleFor(config.Flavor);
        target.Sos($"bpmd {module} C.F2");

        target.RunToBreakpoint();
        SosOutput clrstack = target.Sos("clrstack");
        clrstack.AssertContains("C.F2");
    }

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task RawBpmd_ClearsBreakpointsAndBreaksOnSourceLine(TestConfig config)
    {
        Assert.Equal(Liveness.Live, config.Liveness);

        using LiveTarget target = (LiveTarget)await Targets.GetTargetAsync(config);

        string module = TargetCatalog.Get(TargetCatalog.DivZero).ModuleFor(config.Flavor);
        target.Sos($"bpmd {module} C.F2");
        target.RunToBreakpoint();
        target.Sos("clrstack").AssertContains("C.F2");

        target.ClearBreakpoints();
        target.Sos("bpmd DivZero.cs:14");
        target.RunToBreakpoint();
        SosRow firstManagedFrame = target.Clrstack().First(row => !row["InternalFrame"].AsBoolean());
        Assert.Contains("C.DivideByZero", firstManagedFrame["Function"].Value, StringComparison.Ordinal);
    }

    [SosTheory(SkipTestWithoutData = true)]
    [MemberData(nameof(NoFutureModuleMatrix))]
    public async Task RawBpmd_NoFutureModule_DoesNotBreakWhenModuleNotLoaded(TestConfig config)
    {
        using LiveTarget target = (LiveTarget)await Targets.GetTargetAsync(config);

        string module = TargetCatalog.Get(TargetCatalog.Scenarios).ModuleFor(config.Flavor);
        target.Sos($"bpmd -nofuturemodule {module} SosHarnessScenarios.AtHeap");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => target.RunToBreakpoint());
        Assert.Contains("exited without hitting a breakpoint", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [SosTheory]
    [MemberData(nameof(Matrix))]
    public async Task RawBpmd_MethodDesc_IlOffset_And_Clear(TestConfig config)
    {
        using LiveTarget target = (LiveTarget)await Targets.GetTargetAsync(config);

        string module = TargetCatalog.Get(TargetCatalog.DivZero).ModuleFor(config.Flavor);

        // Stop at the first C.DivideByZero call (inside F1's try/catch) so C.F2, C.F3, and C.DivideByZero
        // are all loaded and JIT-compiled before Main calls F2 -> F3 -> DivideByZero a second time.
        target.Sos($"bpmd {module} C.DivideByZero");
        target.RunToBreakpoint();
        target.Sos("clrstack").AssertContains("C.DivideByZero");

        // Clear a single pending breakpoint by ID.
        target.Sos($"bpmd {module} C.F2");
        target.Sos("bpmd -clear 1").AssertContains("Cleared");

        // Break by MethodDesc (-md) on the second C.F3 invocation.
        target.ClearBreakpoints();
        ulong f3MethodDesc = target.Name2EE($"{module}!C.F3").Single.MethodDesc!.Value;
        target.Sos($"bpmd -md {f3MethodDesc:x}");
        target.RunToBreakpoint();
        target.Sos("clrstack").AssertContains("C.F3");

        // Break at an explicit IL offset on the second C.DivideByZero invocation.
        target.ClearBreakpoints();
        ulong divZeroMethodDesc = target.Name2EE($"{module}!C.DivideByZero").Single.MethodDesc!.Value;
        DumpIlResult il = target.DumpIl(divZeroMethodDesc);
        int ilOffset = il.Instructions.Count > 1 ? il.Instructions[1].Offset : il.Instructions[0].Offset;
        target.Sos($"bpmd {module} C.DivideByZero {ilOffset:x}");
        target.RunToBreakpoint();
        target.Sos("clrstack").AssertContains("C.DivideByZero");
    }
}
