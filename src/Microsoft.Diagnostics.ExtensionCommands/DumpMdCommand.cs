// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumpmd", Help = "Displays information about a MethodDesc structure at the specified address.")]
    public sealed class DumpMdCommand(IServiceProvider services, RuntimeWrapper runtime, IRuntime runtimeInfo, IMemoryService memory, ITarget target) : SosDacCommandBase(services, runtime)
    {
        [Argument<string>(Name = "address", Help = "MethodDesc address in hexadecimal or a debugger expression.")]
        public string Address { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            ulong address = 0;
            if (Address is not null && !TryParseAddressOrExpression(Address, out address))
            {
                throw new DiagnosticsException($"Invalid parameter {Address}");
            }

            int pointerSize = memory.PointerSize;
            DacMethodDescRenderer renderer = new(Dac, Console, pointerSize, target.OperatingSystem == OSPlatform.Windows, runtimeInfo.RuntimeVersion, UseDml(target.Host.HostType, DmlEnabled));
            renderer.Write(ToClrDataAddress(address, pointerSize));
        }
    }
}
