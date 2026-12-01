// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal readonly struct ComWrapperOutput(ISOSDacInterface dac, IConsoleService console, int pointerSize, bool dml)
    {
        internal string Pointer(ulong address) => DacCommandHelpers.FormatDacAddress(address, pointerSize, upperCase: true);

        internal void WriteObject(string label, ulong address)
        {
            console.Write(label);
            DacCommandHelpers.WriteDacAddressLink(console, address, pointerSize, "DumpObj", dml, forceDml: dml);
            console.WriteLine();
        }

        internal void WriteInterfaces(DacpCOMInterfacePointerData[] entries, bool rcw)
        {
            int width = pointerSize * 2;
            string contextHeader = rcw ? $" {"Context".PadLeft(width)}" : "";
            console.WriteLine($"{"IP".PadLeft(width)}{contextHeader} {"MT".PadLeft(width)} Type");
            foreach (DacpCOMInterfacePointerData entry in entries)
            {
                console.CancellationToken.ThrowIfCancellationRequested();
                if (rcw && entry.methodTable == 0)
                {
                    // The Jupiter entry is already shown in the RCW summary.
                    continue;
                }

                console.Write(Pointer(entry.interfacePtr));
                if (rcw)
                {
                    console.Write($" {Pointer(entry.comContext)}");
                }
                console.Write(" ");
                DacCommandHelpers.WriteDacAddressLink(console, entry.methodTable, pointerSize, "DumpMT", dml, forceDml: dml);
                string type = entry.methodTable == 0 ? "IDispatch/IUnknown" : DacCommandHelpers.GetMethodTableName(dac, entry.methodTable) ?? "";
                console.WriteLine($" {type}");
            }
        }

        internal static DacpCOMInterfacePointerData[] AllocateInterfaces(int count)
        {
            if (count < 0)
            {
                throw new DiagnosticsException("Error requesting COM interface pointers");
            }
            try
            {
                // Supply an array even for zero entries, as the native command does.
                return new DacpCOMInterfacePointerData[count];
            }
            catch (System.OutOfMemoryException)
            {
                throw new DiagnosticsException("SOS Error: Out of memory");
            }
        }
    }
}
