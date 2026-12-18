// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using BOOL = Microsoft.Diagnostics.DataContractReader.Legacy.Interop.BOOL;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumprcw", Help = "Displays information about a Runtime Callable Wrapper.")]
    public sealed class DumpRcwCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory)
        : SosDacCommandBase(services, runtime)
    {
        [Argument<string>(Name = "address", Help = "RCW address in hexadecimal or as a debugger expression.")]
        public string? Address { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (Address is null)
            {
                throw new DiagnosticsException("Missing RCW address");
            }
            if (!TryParseAddressOrExpression(Address, out ulong address) || AsTargetAddress(address) == 0)
            {
                throw new DiagnosticsException($"Invalid RCW {Address}");
            }

            ISOSDacInterface dac = Dac;
            ulong rcw = AsDacAddress(address);
            ComWrapperOutput output = new(dac, Console, memory.PointerSize, UseDml(target.Host.HostType, DmlEnabled));
            BOOL isComWrappersRcw = default;
            if (dac is ISOSDacInterface10 wrappers && wrappers.IsComWrappersRCW(rcw, &isComWrappersRcw) >= 0 && isComWrappersRcw != BOOL.FALSE)
            {
                ClrDataAddress identity = default;
                if (wrappers.GetComWrappersRCWData(rcw, &identity) < 0)
                {
                    throw new DiagnosticsException("Error requesting RCW data");
                }

                WriteLine("ComWrappers RCW found");
                WriteLine($"Identity:       {output.Pointer(identity)}");
                return;
            }

            if (target.OperatingSystem != OSPlatform.Windows)
            {
                throw new DiagnosticsException("Error requesting RCW data. Only ComWrappers RCWs are supported on non-Windows targets.");
            }

            DacpRCWData data = default;
            if (dac.GetRCWData(rcw, &data) != 0)
            {
                throw new DiagnosticsException("Error requesting RCW data");
            }
            int dcomProxy = 0;
            bool isDcomProxy = dac is ISOSDacInterface2 dac2 && dac2.IsRCWDCOMProxy(rcw, &dcomProxy) >= 0 && dcomProxy != 0;

            output.WriteObject("Managed object:             ", data.managedObject);
            WriteLine($"Creating thread:            {output.Pointer(data.creatorThread)}");
            WriteLine($"IUnknown pointer:           {output.Pointer(data.unknownPointer)}");
            WriteLine($"COM Context:                {output.Pointer(data.ctxCookie)}");
            WriteLine($"Managed ref count:          {data.refCount}");
            WriteLine($"IUnknown V-table pointer :  {output.Pointer(data.vtablePtr)} (captured at RCW creation time)");
            WriteLine("Flags:                      " +
                (data.isDisconnected != BOOL.FALSE ? "IsDisconnected " : "") +
                (data.supportsIInspectable != BOOL.FALSE ? "SupportsIInspectable " : "") +
                (data.isAggregated != BOOL.FALSE ? "IsAggregated " : "") +
                (data.isContained != BOOL.FALSE ? "IsContained " : "") +
                (data.isJupiterObject != BOOL.FALSE ? "IsJupiterObject " : "") +
                (data.isFreeThreaded != BOOL.FALSE ? "IsFreeThreaded " : "") +
                (data.identityPointer == rcw ? "IsUnique " : "") +
                (isDcomProxy ? "IsDCOMProxy " : ""));
            if (data.isJupiterObject != BOOL.FALSE)
            {
                WriteLine($"IJupiterObject:    {output.Pointer(data.jupiterObject)}");
            }

            WriteLine("COM interface pointers:");
            DacpCOMInterfacePointerData[] entries = ComWrapperOutput.AllocateInterfaces(data.interfaceCount);
            if (dac.GetRCWInterfaces(rcw, (uint)entries.Length, entries, null) != 0)
            {
                throw new DiagnosticsException("Error requesting COM interface pointers");
            }
            output.WriteInterfaces(entries, rcw: true);
        }
    }
}
