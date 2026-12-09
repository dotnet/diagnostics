// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime;
using SOS.Hosting;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "clrstack", Help = "Provides a stack trace of managed code only.")]
public sealed class ClrStackCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory, IThreadService threads, ManagedSourceLineService sourceLines, ISymbolService symbols)
    : SosDacCommandBase(services, runtime)
{
    [Option<bool>(Name = "-a", Help = "Display both parameters and locals.")]
    public bool All { get; set; }

    [Option<bool>(Name = "-p", Help = "Display parameters for each managed frame.")]
    public bool Parameters { get; set; }

    [Option<bool>(Name = "-l", Help = "Display local variables for each managed frame.")]
    public bool Locals { get; set; }

    [Option<bool>(Name = "-i", Help = "Use ICorDebug interfaces to walk the managed stack and inspect variables.")]
    public bool UseICorDebug { get; set; }

    [Option<bool>(Name = "-gc", Help = "Display GC references for each frame.")]
    public bool GCReferences { get; set; }

    [Option<bool>(Name = "-f", Help = "Display full stacks including native frames.")]
    public bool Full { get; set; }

    [Option<bool>(Name = "-r", Help = "Display register values for each frame.")]
    public bool Registers { get; set; }

    [Option<bool>(Name = "-all", Help = "Display stacks for all managed threads.")]
    public bool AllThreads { get; set; }

    [Option<bool>(Name = "-n", Help = "Suppress source line information.")]
    public bool SuppressSourceLines { get; set; }

    [Option<uint>(Name = "-c", Help = "Limit the number of frames printed per thread. Zero means no limit.")]
    public uint FrameCount { get; set; }

    [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Display debugger markup and links.")]
    public bool DmlEnabled { get; set; }

    [Argument<string[]>(Name = "arguments", Help = "Optional variable name and/or frame index for -i.")]
    public string[]? Arguments { get; set; }

    public override void Invoke()
    {
        bool showParams = Parameters || All;
        bool showLocals = Locals || All;
        if ((showParams || showLocals) && WarnIfMinidumpSafeMode())
        {
            return;
        }

        if (UseICorDebug)
        {
            InvokeICorDebug(showParams, showLocals);
            return;
        }

        InvokeDac(showParams, showLocals);
    }

    private void InvokeDac(bool showParams, bool showLocals)
    {
        CheckDacLayoutVersion();
        if (Dac is not IXCLRDataProcess process)
        {
            throw new DiagnosticsException("Unable to acquire IXCLRDataProcess.");
        }

        (int size, uint flags) = GetStackContext(target.Architecture);
        byte[] context = new byte[size];
        bool dml = UseDml(target.Host.HostType, DmlEnabled);
        bool forceDml = target.Host.HostType == HostType.DbgEng && DmlEnabled;
        bool suppressLines = SuppressSourceLines || !sourceLines.SourceLinesEnabled;
        ClrStackDac walker = new(Services, Console, Dac, target, memory, threads, sourceLines, Full, Registers, GCReferences, showParams, showLocals, suppressLines, dml, forceDml, FrameCount);

        if (AllThreads)
        {
            DacThreadStore store = new(Dac, memory, Console.CancellationToken);
            foreach ((_, DacpThreadData thread) in store.Enumerate(store.Read().firstThread))
            {
                if (thread.osThreadId != 0)
                {
                    WriteLine($"OS Thread Id: 0x{thread.osThreadId:x}");
                    walker.WriteStack(process, unchecked((uint)thread.osThreadId), context, flags);
                }
            }
        }
        else
        {
            IThread thread = Services.GetRequiredService<IContextService>().GetCurrentThread() ??
                throw new DiagnosticsException("No current thread.");
            WriteLine($"OS Thread Id: 0x{thread.ThreadId:x} ({thread.ThreadIndex})");
            walker.WriteStack(process, thread.ThreadId, context, flags);
        }
    }

    private void InvokeICorDebug(bool showParams, bool showLocals)
    {
        string? varToExpand = null;
        int onlyShowFrame = -1;
        if (Arguments is { Length: > 0 })
        {
            string first = Arguments[0];
            if (Arguments.Length == 1 && IsAllDigits(first) && int.TryParse(first, out int parsedFrame))
            {
                onlyShowFrame = parsedFrame;
            }
            else
            {
                varToExpand = first;
                if (Arguments.Length > 1 && int.TryParse(Arguments[1], out int frameIdx))
                {
                    onlyShowFrame = frameIdx;
                }
            }
        }

        if (!string.IsNullOrEmpty(varToExpand))
        {
            showParams = showLocals = true;
        }

        IThread thread = Services.GetRequiredService<IContextService>().GetCurrentThread() ??
            throw new DiagnosticsException("No current thread.");
        (int size, uint flags) = GetStackContext(target.Architecture);
        bool dml = UseDml(target.Host.HostType, DmlEnabled);
        ClrStackICorDebug icorDebug = new(Services, Console, Runtime, target, memory, threads, symbols, dml, showParams, showLocals, varToExpand, onlyShowFrame);
        icorDebug.WriteStack(thread.ThreadId, size, flags, FrameCount);
    }

    private static bool IsAllDigits(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    private static (int Size, uint Flags) GetStackContext(Architecture architecture) => architecture switch
    {
        Architecture.X86 => (X86Context.Size, X86Context.ContextControl | X86Context.ContextInteger | X86Context.ContextFloatingPoint),
        Architecture.X64 => (AMD64Context.Size, AMD64Context.ContextControl | AMD64Context.ContextInteger | AMD64Context.ContextFloatingPoint),
        Architecture.Arm => (ArmContext.Size, ArmContext.ContextControl | ArmContext.ContextInteger | ArmContext.ContextFloatingPoint),
        Architecture.Arm64 => (Arm64Context.Size, Arm64Context.ContextControl | Arm64Context.ContextInteger | Arm64Context.ContextFloatingPoint),
        (Architecture)6 /* LoongArch64 */ => (LoongArch64Context.Size, LoongArch64Context.ContextControl | LoongArch64Context.ContextInteger | LoongArch64Context.ContextFloatingPoint),
        (Architecture)9 /* RiscV64 */ => (RiscV64Context.Size, RiscV64Context.ContextControl | RiscV64Context.ContextInteger | RiscV64Context.ContextFloatingPoint),
        _ => throw new PlatformNotSupportedException($"Unsupported architecture: {architecture}"),
    };
}
