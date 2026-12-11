// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Globalization;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "bpmd", Aliases = ["BPMD"], Help = "Creates a breakpoint at the specified managed method in the specified module.")]
public sealed class BpmdCommand(IServiceProvider services, ITarget? target = null) : CommandBase(services)
{
    [Option<string>(Name = "-md", Help = "MethodDesc pointer in hexadecimal.")]
    public string? MethodDesc { get; set; }

    [Option<bool>(Name = "-nofuturemodule", Help = "Suppress creating a pending breakpoint if the module is not yet loaded.")]
    public bool NoFutureModule { get; set; }

    [Option<bool>(Name = "-list", Help = "List all pending breakpoints.")]
    public bool List { get; set; }

    [Option<int?>(Name = "-clear", Help = "Remove the specified 1-based pending breakpoint.")]
    public int? ClearIndex { get; set; }

    [Option<bool>(Name = "-clearall", Help = "Remove all pending breakpoints.")]
    public bool ClearAll { get; set; }

    [Argument<string[]>(Name = "arguments", Help = "<module name> <method name> [<il offset>] or <filename>:<line number>")]
    public string[]? Arguments { get; set; }

    public override void Invoke()
    {
        string prefix = target?.Host.HostType == HostType.DbgEng ? "!" : string.Empty;
        if (target is null || target.IsDump)
        {
            WriteLine($"{prefix}bpmd is not supported on a dump file.");
            return;
        }

        BpmdService? bpmd = Services.GetService<BpmdService>();
        if (bpmd is null)
        {
            throw new DiagnosticsException("bpmd requires a live DbgEng or LLDB target.");
        }

        string[] args = Arguments ?? [];
        int commandCount = 0;
        bool badParam = false;
        Action? action = null;

        if (!string.IsNullOrEmpty(MethodDesc))
        {
            commandCount++;
            if (args.Length != 0 || !TryParseAddress(MethodDesc, out ulong methodDescAddr) || methodDescAddr == 0)
            {
                badParam = true;
            }
            else
            {
                action = () => bpmd.AddMethodDescBreakpoint(methodDescAddr);
            }
        }

        if (List)
        {
            commandCount++;
            if (args.Length != 0)
            {
                badParam = true;
            }
            else
            {
                action = bpmd.ListBreakpoints;
            }
        }

        if (ClearAll)
        {
            commandCount++;
            if (args.Length != 0)
            {
                badParam = true;
            }
            else
            {
                action = bpmd.ClearAllBreakpoints;
            }
        }

        if (ClearIndex.HasValue)
        {
            commandCount++;
            if (args.Length != 0 || ClearIndex.Value <= 0)
            {
                badParam = true;
            }
            else
            {
                int index = ClearIndex.Value;
                action = () => bpmd.ClearBreakpoint(index);
            }
        }

        if (args.Length >= 1 && args.Length <= 3)
        {
            commandCount++;
            int colonIndex = args[0].LastIndexOf(':');
            if (colonIndex > 0)
            {
                string sourceFile = args[0][..colonIndex];
                string lineText = args[0][(colonIndex + 1)..];
                if (!int.TryParse(lineText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lineNumber))
                {
                    WriteLine("Unable to parse line number");
                    badParam = true;
                }
                else if (lineNumber <= 0)
                {
                    WriteLine("Line number must be positive");
                    badParam = true;
                }
                else if (args.Length != 1)
                {
                    badParam = true;
                }
                else
                {
                    action = () => bpmd.AddSourceLineBreakpoint(sourceFile, lineNumber, NoFutureModule);
                }
            }
            else
            {
                uint ilOffset = 0;
                if (args.Length < 2 || (args.Length == 3 && !TryParseOffset(args[2], out ilOffset)))
                {
                    badParam = true;
                }
                else
                {
                    action = () => bpmd.AddMethodBreakpoint(args[0], args[1], ilOffset, NoFutureModule);
                }
            }
        }
        else if (args.Length > 3)
        {
            badParam = true;
        }

        if (badParam || commandCount != 1 || action is null)
        {
            PrintUsage(prefix);
            return;
        }

        action();
    }

    private static bool TryParseOffset(string text, out uint offset)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
        }
        return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset);
    }

    private void PrintUsage(string prefix)
    {
        WriteLine($"Usage: {prefix}bpmd -md <MethodDesc pointer>");
        WriteLine($"Usage: {prefix}bpmd [-nofuturemodule] <module name> <managed function name> [<il offset>]");
        WriteLine($"Usage: {prefix}bpmd <filename>:<line number>");
        WriteLine($"Usage: {prefix}bpmd -list");
        WriteLine($"Usage: {prefix}bpmd -clear <pending breakpoint number>");
        WriteLine($"Usage: {prefix}bpmd -clearall");
        WriteLine($"See \"{prefix}soshelp bpmd\" for more details.");
    }
}
