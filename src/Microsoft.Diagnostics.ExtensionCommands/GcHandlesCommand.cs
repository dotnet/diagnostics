// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "gchandles", Help = "Displays statistics about garbage collector handles in the process.")]
    public sealed class GcHandlesCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host)
        : SosDacCommandBase(services, runtime)
    {
        private const uint RefCounted = 5;
        private const uint Dependent = 6;
        private const uint WeakWinRT = 9;
        private const uint WeakInteriorPointer = 10;

        // Indexed by the DAC's HNDTYPE values, including the fallback for unknown values.
        private static readonly (string Name, string Label)[] s_types =
        [
            ("WeakShort", "Weak Short"),
            ("WeakLong", "Weak Long"),
            ("Strong", "Strong"),
            ("Pinned", "Pinned"),
            ("Variable", "Variable"),
            ("RefCounted", "Ref Count"),
            ("Dependent", "Dependent"),
            ("AsyncPinned", "Async Pinned"),
            ("SizedRef", "SizedRef"),
            ("WeakWinRT", "Weak WinRT"),
            ("WeakInteriorPointer", "Weak Interior Pointer"),
            ("Unknown", "Other"),
        ];

        private static readonly int[] s_summaryOrder = [2, 3, 7, 5, 1, 0, 9, 10, 4, 8, 6, 11];

        [Option<bool>(Name = "--perdomain", Aliases = new[] { "-perdomain" }, Help = "Display statistics for each AppDomain.")]
        public bool PerDomain { get; set; }

        [Option<bool>(Name = "--stat", Aliases = new[] { "-stat" }, Help = "Display statistics without listing individual handles.")]
        public bool StatisticsOnly { get; set; }

        [Option<string>(Name = "--type", Aliases = new[] { "-type" }, Help = "Display only handles of the specified type.")]
        public string HandleType { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }

            int filter = HandleType is null ? -1 : Array.FindIndex(s_types, entry => string.Equals(entry.Name, HandleType, StringComparison.OrdinalIgnoreCase));
            if (HandleType is not null && (filter < 0 || filter == s_types.Length - 1))
            {
                throw new DiagnosticsException($"Unknown handle type '{HandleType}'.");
            }

            List<DomainStats> domains = GetDomains();
            Dictionary<ulong, DomainStats> byAddress = new();
            if (PerDomain)
            {
                foreach (DomainStats domain in domains)
                {
                    byAddress.TryAdd(domain.Address, domain);
                }
            }

            bool dml = UseDml(host.HostType, DmlEnabled);
            int width = memory.PointerSize * 2;
            if (!StatisticsOnly)
            {
                WriteLine($"{"Handle".PadLeft(width)} {"Type",-11} {"Object".PadLeft(width)} {"Size",8} {"Data".PadLeft(width)} Type");
            }

            DacComNullableByRef<ISOSHandleEnum> output = new(isNullRef: false);
            if (Dac.GetHandleEnum(output) < 0 || output.Interface is not ISOSHandleEnum handles)
            {
                throw new DiagnosticsException(IsMinidumpWithoutFullMemory()
                    ? "Unable to display GC handles.\nA minidump without full memory may not have this information."
                    : "Failed to walk the handle table.");
            }

            DacpUsefulGlobalsData globals = default;
            Dac.GetUsefulGlobals(&globals);
            Dictionary<ulong, string> names = new();
            SOSHandleData[] batch = new SOSHandleData[OperatingSystem.IsWindows() ? 256 : 4];
            uint fetched = 0;
            do
            {
                int hr = handles.Next((uint)batch.Length, batch, &fetched);
                if (hr < 0)
                {
                    WriteLine($"Error {hr:x} while walking the handle table.");
                    break;
                }

                for (int i = 0; i < fetched; i++)
                {
                    Console.CancellationToken.ThrowIfCancellationRequested();
                    SOSHandleData handle = batch[i];
                    if (filter >= 0 && handle.Type != (uint)filter)
                    {
                        continue;
                    }

                    DomainStats domain = PerDomain ? byAddress.GetValueOrDefault(handle.AppDomain) : domains[0];
                    ReadHandle(handle, domain, globals, names, dml);
                }
            }
            while (fetched == batch.Length);

            foreach (DomainStats domain in domains)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                if (PerDomain)
                {
                    WriteLine("------------------------------------------------------------------------------");
                    Write("GC Handle Statistics for AppDomain ");
                    WritePointer(domain.Address, "DumpDomain", dml);
                    WriteLine(domain.Suffix);
                }
                if (!StatisticsOnly)
                {
                    WriteLine();
                }

                WriteStatistics(domain, names, dml, filter < 0);
            }
        }

        private unsafe List<DomainStats> GetDomains()
        {
            if (!PerDomain)
            {
                return [new(0, "")];
            }

            DacpAppDomainStoreData store = default;
            if (Dac.GetAppDomainStoreData(&store) != 0 || store.DomainCount < 0)
            {
                throw new DiagnosticsException("Error getting per-appdomain handle information");
            }

            ClrDataAddress[] addresses = new ClrDataAddress[store.DomainCount];
            if (Dac.GetAppDomainList((uint)addresses.Length, addresses, null) != 0)
            {
                throw new DiagnosticsException("Error getting per-appdomain handle information");
            }

            List<DomainStats> domains = new();
            if (store.sharedDomain != 0)
            {
                domains.Add(new(store.sharedDomain, " (Shared Domain)"));
            }

            if (store.systemDomain != 0)
            {
                domains.Add(new(store.systemDomain, " (System Domain)"));
            }

            foreach (ulong address in addresses)
            {
                domains.Add(new(address, ""));
            }

            return domains;
        }

        private unsafe void ReadHandle(SOSHandleData handle, DomainStats domain, DacpUsefulGlobalsData globals, Dictionary<ulong, string> names, bool dml)
        {
            int type = handle.Type < s_types.Length - 1 ? (int)handle.Type : s_types.Length - 1;
            ulong size = 0;
            string name = "<error>";
            if (memory.ReadPointer(ToTargetAddress(handle.Handle, memory.PointerSize), out ulong address))
            {
                if (!memory.ReadPointer(address, out ulong methodTable))
                {
                    throw new DiagnosticsException($"Failed to read memory at Object {FormatDacAddress(address, memory.PointerSize)}.");
                }

                if (methodTable == 0)
                {
                    throw new DiagnosticsException($"Object {FormatDacAddress(address, memory.PointerSize)} has a corrupt method table.");
                }

                methodTable = ToClrDataAddress(methodTable & ~(ulong)(memory.PointerSize - 1), memory.PointerSize);
                DacpMethodTableData data = default;
                if (methodTable == globals.FreeMethodTable && methodTable != 0)
                {
                    name = "<free>";
                }
                else if (Dac.GetMethodTableData(methodTable, &data) == 0)
                {
                    size = data.baseSize;
                    if (data.componentSize != 0)
                    {
                        ulong countAddress = address + (uint)memory.PointerSize;
                        if (memory.Read(ref countAddress, out uint count))
                        {
                            size += (ulong)data.componentSize * (count + (methodTable == globals.StringMethodTable ? 1UL : 0));
                        }
                    }
                    if (OperatingSystem.IsWindows() && memory.PointerSize == 8)
                    {
                        size = Math.Max(size, 24);
                    }

                    if (domain is not null)
                    {
                        (int count, ulong totalSize) = domain.Objects.GetValueOrDefault(methodTable);
                        domain.Objects[methodTable] = (count + 1, totalSize + (uint)size);
                    }
                    if (!StatisticsOnly)
                    {
                        name = GetName(names, methodTable) ?? "<error>";
                    }
                }
            }

            if (domain is not null)
            {
                domain.Handles[type]++;
            }

            if (StatisticsOnly)
            {
                return;
            }

            Write($"{FormatPointer(handle.Handle)} {s_types[type].Name,-11} ");
            WritePointer(address, "DumpObj", dml);
            Write($" {size,8} ");
            switch (handle.Type)
            {
                case RefCounted:
                    Write(handle.RefCount.ToString().PadLeft(memory.PointerSize * 2));
                    break;
                case Dependent:
                    WritePointer(handle.Secondary, "DumpObj", dml);
                    break;
                case WeakWinRT or WeakInteriorPointer:
                    Write(FormatPointer(handle.Secondary));
                    break;
                default:
                    Write(new string(' ', memory.PointerSize * 2));
                    break;
            }
            WriteLine($" {name}");
        }

        private void WriteStatistics(DomainStats domain, Dictionary<ulong, string> names, bool dml, bool summary)
        {
            WriteLine("Statistics:");
            WriteLine($"{"MT".PadLeft(memory.PointerSize * 2)} {"Count",8} {"TotalSize",12} Class Name");
            int total = 0;
            foreach ((ulong methodTable, (int count, ulong size)) in domain.Objects.OrderBy(entry => entry.Value.Size).ThenByDescending(entry => entry.Key))
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                string value = FormatDacAddress(methodTable, memory.PointerSize);
                Console.WriteDmlExec(value, dml ? $"!DumpHeap /d -mt {value}" : null, forceDml: dml);
                WriteLine($" {count,8} {size,12} {GetName(names, methodTable) ?? "UNKNOWN"}");
                total += count;
            }
            WriteLine($"Total {total} objects");

            if (summary)
            {
                WriteLine();
                WriteLine("Handles:");
                foreach (int type in s_summaryOrder)
                {
                    if (domain.Handles[type] != 0)
                    {
                        WriteLine($"    {s_types[type].Label + " Handles:",-21} {domain.Handles[type]}");
                    }
                }
            }
        }

        private string GetName(Dictionary<ulong, string> names, ulong methodTable)
        {
            if (!names.TryGetValue(methodTable, out string name))
            {
                names[methodTable] = name = GetMethodTableName(Dac, methodTable);
            }

            return name;
        }

        private string FormatPointer(ulong address) => FormatDacAddress(address, memory.PointerSize, upperCase: OperatingSystem.IsWindows());

        private void WritePointer(ulong address, string command, bool dml)
        {
            string value = dml ? FormatDacAddress(address, memory.PointerSize) : FormatPointer(address);
            Console.WriteDmlExec(value, dml ? $"!{command} /d {value}" : null, forceDml: dml);
        }

        private sealed class DomainStats(ulong address, string suffix)
        {
            public ulong Address { get; } = address;
            public string Suffix { get; } = suffix;
            public int[] Handles { get; } = new int[s_types.Length];
            public Dictionary<ulong, (int Count, ulong Size)> Objects { get; } = new();
        }
    }
}
