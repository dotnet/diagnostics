// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SOS.TestHarness;
using Xunit;

namespace SOS.Tests;

/// <summary>
/// Exception inspection on the nested-exception crash dump, across the host × flavor matrix. The
/// same assertion body runs under cdb and dotnet-dump, for .NET Core, single-file, and desktop
/// .NET Framework — proving cross-host and cross-flavor equivalence from one test.
/// </summary>
public sealed class PrintExceptionTests
{
    public static TheoryData<TestConfig> NestedMatrix { get; } =
        TestMatrices.CurrentThreadCommands(
            [TargetCatalog.NestedException],
            Liveness.AllValid,
            DumpKind.All);

    public static TheoryData<TestConfig> NoInnerMatrix { get; } =
        TestMatrices.CurrentThreadCommands(
            [TargetCatalog.DivZero, TargetCatalog.SimpleThrow],
            Liveness.AllValid,
            DumpKind.All);

    public static TheoryData<TestConfig> ReflectionMatrix { get; } =
        TestMatrices.CurrentThreadCommands(
            [TargetCatalog.Reflection],
            Liveness.AllValid,
            DumpKind.All);

    public static TheoryData<TestConfig> TaskMatrix { get; } =
        TestMatrices.CurrentThreadCommands(
            [TargetCatalog.TaskNestedException],
            Liveness.AllValid,
            DumpKind.All);

    public static TheoryData<TestConfig> OverflowMatrix { get; } =
        TestMatrices.StackWalk(
            [TargetCatalog.Overflow],
            liveness: Liveness.AllValid);

    public static TheoryData<TestConfig> CcwMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.Core | Flavor.Framework, Host.Cdb);

    public static TheoryData<TestConfig> FrameworkFullDumpMatrix { get; } =
        TestConfig.BuildMatrix([TargetCatalog.NestedException], Flavor.Framework, Host.Cdb, dumpKind: DumpKind.Full);

    [WindowsTheory]
    [MemberData(nameof(FrameworkFullDumpMatrix))]
    public async Task PrintException_WindowsExports(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        ulong address = target.Sos("printexception")["Exception object"].AsUInt64(Sos.Hex);
        foreach (string name in new[] { "PrintException", "pe", "printexception", "Printexception" })
        {
            SosOutput actual = target.Execute($"!sos.{name} {address:x}");
            Assert.Equal(address, actual["Exception object"].AsUInt64(Sos.Hex));
            Assert.Equal("System.InvalidOperationException", actual["Exception type"]);
        }
    }

    [WindowsTheory]
    [MemberData(nameof(FrameworkFullDumpMatrix))]
    public async Task PrintException_SecurityExceptionDetails(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        const string ExceptionType = "System.Security.SecurityException";
        ulong address = target.FirstObjectOfExactType(ExceptionType);
        SosOutput pe = target.Sos($"pe {address:x}");
        Assert.Equal(ExceptionType, pe["Exception type"]);
        Assert.NotEmpty(pe["Message"].Value);
        AssertFrameSequence(pe, ["NestedExceptionTest.Program.DemandUnmanagedCode"]);
        pe.AssertContains("SecurityException Message:");
        int details = pe.Text.IndexOf("SecurityException Message:", StringComparison.Ordinal);
        Assert.Contains("UnmanagedCode", pe.Text[details..]);
    }

    [WindowsTheory]
    [MemberData(nameof(FrameworkFullDumpMatrix))]
    public async Task PrintException_RejectsInvalidObjects(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        target.Sos("pe 1").AssertContains("Invalid exception object: 0000000000000001");

        ulong address = target.FirstObjectOfExactType("System.String");
        target.Sos($"pe {address:x}").AssertContains("Not a valid exception object");
    }

    [WindowsTheory]
    [MemberData(nameof(CcwMatrix))]
    public async Task PrintException_FromCcw(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput current = target.Sos("pe");
        ulong exception = current["Exception object"].AsUInt64(Sos.Hex);
        ulong wrapper = target.Sos($"dumpobj {exception:x}")["CCW"].AsUInt64(Sos.Hex);
        Assert.NotEqual(0UL, wrapper);

        SosOutput fromWrapper = target.Sos($"pe -ccw {wrapper:x}");
        Assert.Equal(exception, fromWrapper["Exception object"].AsUInt64(Sos.Hex));
        Assert.Equal("System.InvalidOperationException", fromWrapper["Exception type"]);
        Assert.Equal("Invalid operation exception, outer", fromWrapper["Message"]);
    }

    [SosTheory]
    [MemberData(nameof(NestedMatrix))]
    public async Task PrintException_Structure(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosOutput pe = target.Sos("printexception");
        pe["Exception object"].AssertValid(Sos.Addr);
        Assert.NotEmpty(pe["Exception type"].Value);
        Assert.NotEmpty(pe["Message"].Value);
        Assert.NotEmpty(pe["InnerException"].Value); // this is present because we are looking at exception with a nested exception
        pe.AssertContains("StackTrace (generated):");
        AssertFrameSequence(pe, ["NestedExceptionTest.Program.Main"]);
        if (config.Host == Host.Cdb && config.Flavor == Flavor.Core)
        {
            pe.AssertContains("NestedExceptionTest!NestedExceptionTest.Program.Main");
        }

        pe["HResult"].AssertValid(Sos.Hex);
        pe.AssertContains("There are nested exceptions on this thread");

        SosOutput nested = target.Sos("printexception -nested");
        nested.AssertContains("Nested exception");
        nested.AssertContains("System.InvalidOperationException");
        nested.AssertContains("Invalid operation exception, outer");
        nested.AssertContains("System.FormatException");
        nested.AssertContains("Bad format exception, inner");
        Assert.Matches(@"HResult:\s+80131509", nested.Text);
        Assert.Matches(@"HResult:\s+80131537", nested.Text);
        if (nested.Text.Split("NestedExceptionTest.Program.Main").Length - 1 < 2)
        {
            throw nested.Fail("outer and inner NestedExceptionTest.Program.Main frames");
        }

        SosOutput lines = target.Sos("printexception -lines");
        lines.AssertContains("NestedExceptionTest.Program.Main");
        AssertFrameSequence(
            lines,
            ["NestedExceptionTest.Program.Main"],
            ["NestedExceptionTest.cs @ "]);
        if (config.Flavor == Flavor.Framework)
        {
            Assert.Matches(@"NestedExceptionTest\.cs @ (11|20)", lines.Text);
        }
        else
        {
            lines.AssertContains("NestedExceptionTest.cs @ 20");
        }
    }

    [SosTheory]
    [MemberData(nameof(NestedMatrix))]
    public async Task PrintException_Data(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();

        SosOutput pe = target.Sos("printexception");
        Assert.Equal("System.InvalidOperationException", pe["Exception type"]);
        Assert.Equal("Invalid operation exception, outer", pe["Message"]);
        pe["InnerException"].AssertContains("System.FormatException");

        AssertFrameSequence(pe, ["NestedExceptionTest.Program.Main"]);

        Assert.Equal(0x80131509u, pe.Field("HResult").AsUInt32(Sos.Hex));

        ulong innerExceptionAddr = pe["InnerException"].Extract(Sos.Addr);
        SosOutput inner = target.Sos($"pe {innerExceptionAddr:x}");
        Assert.Equal("System.FormatException", inner["Exception type"]);
        Assert.Equal("Bad format exception, inner", inner["Message"]);
        Assert.Equal("<none>", inner["InnerException"]);
        Assert.Equal(0x80131537u, inner.Field("HResult").AsUInt32(Sos.Hex));
        AssertFrameSequence(inner, ["NestedExceptionTest.Program.Main"]);

        target.Sos("printexception /d").AssertContains("System.InvalidOperationException");
    }

    [SosTheory]
    [MemberData(nameof(NoInnerMatrix))]
    public async Task PrintException_NoInnerException(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        (string exceptionType, string message, uint hresult, string[] functions, string[] sourceLines) = config.Target switch
        {
            TargetCatalog.DivZero => (
                "System.DivideByZeroException",
                "Attempted to divide by zero.",
                0x80020012,
                new[] { "C.DivideByZero", "C.F3", "C.F2", "C.Main" },
                new[]
                {
                    "DivZero.cs @ 15",
                    "DivZero.cs @ 24",
                    "DivZero.cs @ 36",
                    config.Flavor == Flavor.Framework ? "DivZero.cs @ 56" : "DivZero.cs @ 57",
                }),
            TargetCatalog.SimpleThrow => (
                "System.InvalidOperationException",
                "Throwing an invalid operation....",
                0x80131509,
                new[] { "UserObject.UseObject", "Simple.Main" },
                new[] { "UserObject.cs @ 19", "SimpleThrow.cs @ 12" }),
            _ => throw new ArgumentOutOfRangeException(nameof(config), config.Target, "unexpected target"),
        };

        SosOutput pe = target.Sos("printexception");
        Assert.Equal(exceptionType, pe["Exception type"]);
        Assert.Equal(message, pe["Message"]);
        Assert.Equal("<none>", pe["InnerException"]);
        Assert.Equal(hresult, pe.Field("HResult").AsUInt32(Sos.Hex));
        AssertFrameSequence(pe, functions);

        SosOutput nested = target.Sos("printexception -nested");
        Assert.Equal(exceptionType, nested["Exception type"]);
        Assert.Equal(message, nested["Message"]);
        Assert.Equal("<none>", nested["InnerException"]);
        Assert.Equal(hresult, nested.Field("HResult").AsUInt32(Sos.Hex));
        AssertFrameSequence(nested, functions);

        SosOutput lines = target.Sos("printexception -lines");
        Assert.Equal(exceptionType, lines["Exception type"]);
        Assert.Equal(message, lines["Message"]);
        Assert.Equal("<none>", lines["InnerException"]);
        Assert.Equal(hresult, lines.Field("HResult").AsUInt32(Sos.Hex));
        AssertFrameSequence(lines, functions, sourceLines);
    }

    [SosTheory]
    [MemberData(nameof(OverflowMatrix))]
    public async Task PrintException_StackOverflow(TestConfig config)
    {
        SOSTestSkips.SkipStackOverflowDump(config);

        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        target.Sos("clrthreads -managedexception");
        SosOutput exception = target.Sos("printexception");

        // DbgEng only provides a first-chance STATUS_STACK_OVERFLOW stop before the CLR records the
        // last-thrown managed exception; continuing exits the process without a usable second-chance stop.
        if (config.Liveness == Liveness.Live && OperatingSystem.IsWindows())
        {
            exception.AssertContains("There is no current managed exception on this thread");
            return;
        }

        exception["Exception object"].AssertValid(Sos.Addr);
        Assert.Equal("System.StackOverflowException", exception["Exception type"]);
        Assert.Equal("<none>", exception["Message"]);
        Assert.Equal("<none>", exception["InnerException"]);
        exception.AssertContains("StackTrace (generated):");
    }

    [SosTheory]
    [MemberData(nameof(ReflectionMatrix))]
    public async Task PrintException_ReflectionInnerException(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput pe = target.Sos("printexception");
        Assert.Equal("System.Reflection.TargetInvocationException", pe["Exception type"]);
        Assert.Equal("Exception has been thrown by the target of an invocation.", pe["Message"]);
        pe["InnerException"].AssertContains("System.Exception");
        Assert.Equal(0x80131604u, pe.Field("HResult").AsUInt32(Sos.Hex));
        pe.Table(("SP", Sos.Addr), ("IP", Sos.Addr), ("Function", Sos.ModuleFunctionWithOffset))
            .AssertContainsRow(row => row["Function"].Contains("RefLoader.Loader.Main"), "Function contains RefLoader.Loader.Main");

        ulong innerExceptionAddr = pe["InnerException"].Extract(Sos.Addr);
        SosOutput inner = target.Sos($"printexception {innerExceptionAddr:x}");
        Assert.Equal("System.Exception", inner["Exception type"]);
        Assert.Equal("Exception from InvokedCode.Invoked.ExceptionNoHandler()", inner["Message"]);
        Assert.Equal(0x80131500u, inner.Field("HResult").AsUInt32(Sos.Hex));

        SosOutput nested = target.Sos("printexception -nested");
        nested.AssertContains("System.Reflection.TargetInvocationException");
        nested.AssertContains("System.Exception");

        SosOutput lines = target.Sos("printexception -lines");
        AssertFrameSequence(lines, ["RefLoader.Loader.Main"], ["ReflectionTest.cs @ "]);
    }

    [SosTheory]
    [MemberData(nameof(TaskMatrix))]
    public async Task PrintException_TaskExceptionChain(TestConfig config)
    {
        using Target target = await Targets.GetTargetAsync(config);
        target.GoToFirstStop();
        using IDisposable session = target.AcquireDebuggerSession();

        SosOutput aggregate = target.Sos("printexception");
        Assert.Equal("System.AggregateException", aggregate["Exception type"]);
        aggregate["Message"].AssertContains("One or more errors occurred.");
        aggregate["InnerException"].AssertContains("System.FormatException");
        AssertFrameSequence(aggregate, ["System.Threading.Tasks.Task.Wait", "RandomTest.RandomUserTask.WaitTask", "SosTests.TaskException.Main"]);

        ulong formatAddress = aggregate["InnerException"].Extract(Sos.Addr);
        SosOutput format = target.Sos($"printexception -lines {formatAddress:x}");
        Assert.Equal("System.FormatException", format["Exception type"]);
        Assert.Equal("Bad format exception, outer.", format["Message"]);
        format["InnerException"].AssertContains("System.InvalidOperationException");
        AssertFrameSequence(format, ["RandomTest.RandomUserTask.<.ctor>"]);
        format.AssertContains("RandomUserTask.cs @ 26");

        ulong innerAddress = format["InnerException"].Extract(Sos.Addr);
        Assert.NotEqual(formatAddress, innerAddress);
        SosOutput inner = target.Sos($"printexception -lines {innerAddress:x}");
        Assert.Equal("System.InvalidOperationException", inner["Exception type"]);
        Assert.Equal("This is an Inner InvalidOperationException.", inner["Message"]);
        Assert.Equal("<none>", inner["InnerException"]);
        AssertFrameSequence(
            inner,
            ["RandomTest.RandomUserTask.InnerException", "RandomTest.RandomUserTask.<.ctor>"],
            ["RandomUserTask.cs @ 38", "RandomUserTask.cs @ 22"]);
    }

    private static void AssertFrameSequence(
        SosOutput output,
        IReadOnlyList<string> expectedFunctions,
        IReadOnlyList<string>? expectedSourceLines = null)
    {
        if (expectedSourceLines is not null && expectedSourceLines.Count != expectedFunctions.Count)
        {
            throw new ArgumentException("Source-line expectations must match the function count.", nameof(expectedSourceLines));
        }

        SosTable table = output.Table("SP", "IP", "Function");
        int searchFrom = 0;
        for (int expectedIndex = 0; expectedIndex < expectedFunctions.Count; expectedIndex++)
        {
            string expectedFunction = expectedFunctions[expectedIndex];
            int row = -1;
            for (int i = searchFrom; i < table.Length; i++)
            {
                if (table.Row(i)["Function"].Value.Contains(expectedFunction, StringComparison.Ordinal))
                {
                    row = i;
                    break;
                }
            }

            if (row < 0)
            {
                throw output.Fail($"ordered stack frame '{expectedFunction}' at or after row {searchFrom}");
            }

            SosRow frame = table.Row(row);
            if (!Sos.Addr.Matches(frame["SP"].Value) || !Sos.Addr.Matches(frame["IP"].Value))
            {
                throw output.Fail($"frame '{expectedFunction}' to contain valid SP and IP addresses");
            }

            string functionCell = frame["Function"].Value;
            int sourceStart = functionCell.LastIndexOf(" [", StringComparison.Ordinal);
            string function = sourceStart >= 0 ? functionCell[..sourceStart] : functionCell;
            if (!Sos.ModuleFunctionWithOffset.Matches(function))
            {
                throw output.Fail($"frame '{expectedFunction}' to contain a module, function, and offset");
            }
            if (expectedSourceLines is not null &&
                !functionCell.Contains(expectedSourceLines[expectedIndex], StringComparison.Ordinal))
            {
                throw output.Fail(
                    $"frame '{expectedFunction}' to contain source annotation '{expectedSourceLines[expectedIndex]}'");
            }

            searchFrom = row + 1;
        }
    }
}
