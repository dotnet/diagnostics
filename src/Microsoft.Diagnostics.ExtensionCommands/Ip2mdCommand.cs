// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "ip2md", Help = "Displays the MethodDesc structure at the specified address in code that has been JIT-compiled.")]
    public sealed class Ip2mdCommand(IServiceProvider services, RuntimeWrapper runtime, IRuntime runtimeInfo, IMemoryService memory, ITarget target, ManagedSourceLineService sourceLines) : SosDacCommandBase(services, runtime)
    {
        [Argument<string>(Name = "address", Help = "Instruction pointer in hexadecimal or a debugger expression.")]
        public string Address { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (!TryParseAddressOrExpression(Address, out ulong address) || address == 0)
            {
                throw new DiagnosticsException($"{Address} is not IP");
            }

            int pointerSize = memory.PointerSize;
            ClrDataAddress ip = ToClrDataAddress(address, pointerSize);
            ClrDataAddress methodDesc = default;
            if (Dac.GetMethodDescPtrFromIP(ip, &methodDesc) != 0)
            {
                throw new DiagnosticsException("Failed to request MethodData, not in JIT code range");
            }

            bool dml = UseDml(target.Host.HostType, DmlEnabled);
            Console.Write("MethodDesc:   ");
            DacCommandHelpers.WriteDacAddressLink(Console, methodDesc, pointerSize, "DumpMD", dml, forceDml: dml);
            Console.WriteLine();
            DacMethodDescRenderer renderer = new(Dac, Console, pointerSize, target.OperatingSystem == OSPlatform.Windows, runtimeInfo.RuntimeVersion, dml);
            renderer.Write(methodDesc, ip);

            if (sourceLines.SourceLinesEnabled && sourceLines.TryGetSourceLine(address, out string fileName, out int line))
            {
                Console.WriteLine($"Source file:  {fileName} @ {line}");
            }
        }
    }
}
