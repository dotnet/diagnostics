// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "findappdomain", Help = "Attempts to resolve the AppDomain of a GC object.")]
    public sealed class FindAppDomainCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host)
        : SosDacCommandBase(services, runtime)
    {
        private const uint HashOrSyncBlockIndex = 0x08000000;
        private const uint HashCode = 0x04000000;
        private const uint SyncBlockIndexMask = 0x03FFFFFF;
        private const uint AppDomainIndexMask = 0x7FF;
        private const int AppDomainIndexShift = 16;

        [Argument<string>(Name = "address", Help = "GC object address in hexadecimal or a debugger expression.")]
        public string Address { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }

            ulong address = 0;
            if (Address is not null && !TryParseAddressOrExpression(Address, out address))
            {
                throw new DiagnosticsException($"Invalid object address or expression: {Address}");
            }

            DacpObjectData obj = default;
            if (address == 0 || Dac.GetObjectData(ToClrDataAddress(address, memory.PointerSize), &obj) < 0)
            {
                WriteLine($"{FormatPointer(address)} is not a valid object");
                return;
            }

            DacpAppDomainStoreData store = default;
            if (Dac.GetAppDomainStoreData(&store) != 0)
            {
                WriteLine("Error getting AppDomain information");
                return;
            }

            bool dml = UseDml(host.HostType, DmlEnabled);
            ulong appDomain = GetObjectDomain(address, obj.MethodTable, store);
            if (appDomain == 0)
            {
                string prefix = host.HostType == HostType.DbgEng ? "!" : "";
                string pointer = FormatPointer(address);
                WriteLine("The type is declared in the shared domain and other");
                WriteLine("methods of finding the AppDomain failed. Try running");
                Console.WriteDmlExec($"{prefix}gcroot {pointer}", dml ? $"!gcroot /d {pointer}" : null, forceDml: dml);
                WriteLine(", and if you find a root on a");
                WriteLine($"stack, check the AppDomain of that stack with {prefix}clrthreads.");
                WriteLine("Note that the Thread could have transitioned between");
                WriteLine("multiple AppDomains.");
                return;
            }

            Write("AppDomain: ");
            WriteDacAddressLink(Console, appDomain, memory.PointerSize, "DumpDomain", dml, forceDml: dml);
            WriteLine();
            if (appDomain == store.sharedDomain)
            {
                WriteLine("Name:      Shared Domain");
                WriteLine("ID:        (shared domain)");
            }
            else if (appDomain == store.systemDomain)
            {
                WriteLine("Name:      System Domain");
                WriteLine("ID:        (system domain)");
            }
            else
            {
                DacpAppDomainData domain = default;
                string name = Dac.GetAppDomainData(appDomain, &domain) == 0 ? GetAppDomainName(Dac, appDomain) : null;
                if (name is null)
                {
                    WriteLine($"Error getting AppDomain {FormatPointer(appDomain)}.");
                    return;
                }

                WriteLine($"Name:      {(name.Length == 0 ? "None" : name)}");
                WriteLine($"ID:        {unchecked((int)domain.dwId)}");
            }
        }

        private unsafe ulong GetObjectDomain(ulong address, ulong methodTable, DacpAppDomainStoreData store)
        {
            DacpMethodTableData mt = default;
            DacpModuleData module = default;
            DacpAssemblyData assembly = default;
            if (Dac.GetMethodTableData(methodTable, &mt) != 0 ||
                Dac.GetModuleData(mt.module, &module) != 0 ||
                Dac.GetAssemblyData(0, module.Assembly, &assembly) != 0)
            {
                return 0;
            }
            if (assembly.ParentDomain != store.sharedDomain)
            {
                return assembly.ParentDomain;
            }
            if (store.sharedDomain == 0 || address < sizeof(uint))
            {
                return 0;
            }

            // Desktop CLR can encode the AppDomain ID directly in the object header.
            ulong headerAddress = address - sizeof(uint);
            if (!memory.Read(ref headerAddress, out uint header))
            {
                return 0;
            }
            bool hasHashOrIndex = (header & HashOrSyncBlockIndex) != 0;
            uint id = hasHashOrIndex ? 0 : (header >> AppDomainIndexShift) & AppDomainIndexMask;
            ulong domain = ResolveSharedAssembly(store.DomainCount, assembly.AssemblyPtr, id);
            if (domain == 0 && hasHashOrIndex && (header & HashCode) == 0)
            {
                DacpSyncBlockData syncBlock = default;
                if (Dac.GetSyncBlockData(header & SyncBlockIndexMask, &syncBlock) == 0)
                {
                    domain = syncBlock.appDomainPtr;
                }
            }
            return domain;
        }

        private unsafe ulong ResolveSharedAssembly(int domainCount, ulong assembly, uint id)
        {
            if (domainCount < 0)
            {
                return 0;
            }
            ClrDataAddress[] addresses = new ClrDataAddress[domainCount];
            if (Dac.GetAppDomainList((uint)domainCount, addresses, null) != 0)
            {
                if (id == 0)
                {
                    WriteLine("Failed to get appdomain list");
                }
                return 0;
            }

            ulong match = 0;
            foreach (ulong address in addresses)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                DacpAppDomainData domain = default;
                if (Dac.GetAppDomainData(address, &domain) != 0 || domain.AssemblyCount < 0)
                {
                    if (id == 0)
                    {
                        WriteLine($"Unable to get AppDomain {FormatPointer(address)}");
                    }
                    return 0;
                }

                if (id != 0)
                {
                    if (domain.dwId == id)
                    {
                        return address;
                    }
                    continue;
                }

                if (domain.AssemblyCount != 0)
                {
                    ClrDataAddress[] assemblies = new ClrDataAddress[domain.AssemblyCount];
                    if (Dac.GetAssemblyList(domain.AppDomainPtr, assemblies.Length, assemblies, null) != 0)
                    {
                        WriteLine("Unable to get array of Assemblies");
                        return 0;
                    }
                    foreach (ulong candidate in assemblies)
                    {
                        Console.CancellationToken.ThrowIfCancellationRequested();
                        if (candidate == assembly)
                        {
                            if (match != 0)
                            {
                                return 0;
                            }
                            match = domain.AppDomainPtr;
                        }
                    }
                }
            }
            return match;
        }

        private string FormatPointer(ulong address) => FormatDacAddress(address, memory.PointerSize, upperCase: OperatingSystem.IsWindows());
    }
}
