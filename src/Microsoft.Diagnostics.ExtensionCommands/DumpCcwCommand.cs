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
    [Command(Name = "dumpccw", Help = "Displays information about a COM Callable Wrapper.")]
    public sealed class DumpCcwCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory)
        : SosDacCommandBase(services, runtime)
    {
        [Argument<string>(Name = "address", Help = "CCW address or COM interface pointer in hexadecimal or as a debugger expression.")]
        public string? Address { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (Address is null)
            {
                throw new DiagnosticsException("Missing CCW address");
            }
            if (!TryParseAddressOrExpression(Address, out ulong address) || AsTargetAddress(address) == 0)
            {
                throw new DiagnosticsException($"Invalid CCW {Address}");
            }

            ISOSDacInterface dac = Dac;
            ulong ccw = AsDacAddress(address);
            ComWrapperOutput output = new(dac, Console, memory.PointerSize, UseDml(target.Host.HostType, DmlEnabled));
            BOOL isComWrappersCcw = default;
            if (dac is ISOSDacInterface10 wrappers && wrappers.IsComWrappersCCW(ccw, &isComWrappersCcw) >= 0 && isComWrappersCcw != BOOL.FALSE)
            {
                ClrDataAddress managedObject = default;
                int refCount = 0;
                if (wrappers.GetComWrappersCCWData(ccw, &managedObject, &refCount) < 0)
                {
                    throw new DiagnosticsException("Error requesting CCW data");
                }

                WriteLine("ComWrappers CCW found");
                output.WriteObject("Managed object:    ", managedObject);
                WriteLine($"Ref count:         {refCount}");
                return;
            }

            if (target.OperatingSystem != OSPlatform.Windows)
            {
                throw new DiagnosticsException("Error requesting CCW data. Only ComWrappers CCWs are supported on non-Windows targets.");
            }

            DacpCCWData data = default;
            if (dac.GetCCWData(ccw, &data) != 0)
            {
                throw new DiagnosticsException("Error requesting CCW data");
            }
            if (AsTargetAddress(data.ccwAddress) != AsTargetAddress(ccw))
            {
                WriteLine($"CCW:               {output.Pointer(data.ccwAddress)}");
            }

            output.WriteObject("Managed object:    ", data.managedObject);
            WriteLine($"Outer IUnknown:    {output.Pointer(data.outerIUnknown)}");
            WriteLine($"Ref count:         {data.refCount}{(data.isNeutered != BOOL.FALSE ? " (NEUTERED)" : "")}");
            WriteLine($"Flags:             {(data.isExtendsCOMObject != BOOL.FALSE ? "IsExtendsCOMObject " : "")}{(data.isAggregated != BOOL.FALSE ? "IsAggregated " : "")}");
            if (data.jupiterRefCount > 0)
            {
                bool jupiter = data.isPegged != BOOL.FALSE;
                bool clr = data.isGlobalPegged != BOOL.FALSE;
                string peggedBy = jupiter || clr ? ", Pegged by" : "";
                WriteLine($"Jupiter ref count: {data.jupiterRefCount}{peggedBy}{(jupiter ? " Jupiter " : "")}{(jupiter && clr ? "&" : "")}{(clr ? " CLR " : "")}");
            }

            WriteLine($"RefCounted Handle: {output.Pointer(data.handle)}{(data.hasStrongRef != BOOL.FALSE ? " (STRONG)" : " (WEAK)")}");
            WriteLine("COM interface pointers:");
            DacpCOMInterfacePointerData[] entries = ComWrapperOutput.AllocateInterfaces(data.interfaceCount);
            if (dac.GetCCWInterfaces(ccw, (uint)entries.Length, entries, null) != 0)
            {
                throw new DiagnosticsException("Error requesting COM interface pointers");
            }
            output.WriteInterfaces(entries, rcw: false);
        }
    }
}
