// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "savemodule", Aliases = new[] { "savemodules" }, Help = "Saves one module to a file, or all managed modules to a directory with -all.")]
    [Command(Name = "saveallmodules", DefaultOptions = "-all", Help = "Saves all managed modules to a directory.")]
    public sealed class SaveModuleCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory, IModuleService modules)
        : SosDacCommandBase(services, runtime)
    {
        private IMemoryRegion[]? _regions;

        [Option<bool>(Name = "--all", Aliases = new[] { "-all" }, Help = "Save all managed modules to the destination directory.")]
        public bool All { get; set; }

        [Argument<string[]>(Name = "arguments", Help = "Module address and destination file, or a destination directory with -all.")]
        public string[]? Arguments { get; set; }

        public override void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (target.OperatingSystem != OSPlatform.Windows)
            {
                WriteLine("This command is only supported for Windows targets");
                return;
            }

            if (All)
            {
                if (Arguments is not [string directory] || !Directory.Exists(directory))
                {
                    throw new DiagnosticsException("Specify an existing destination directory: savemodule -all <directory>");
                }
                SaveAll(directory);
            }
            else
            {
                if (Arguments is not [string address, string path] || string.IsNullOrWhiteSpace(path))
                {
                    throw new DiagnosticsException("Usage: savemodule <address> <file to save>");
                }
                if (!TryParseAddressOrExpression(address, out ulong value) || AsTargetAddress(value) == 0)
                {
                    throw new DiagnosticsException($"Invalid module address: {address}");
                }
                SaveImage(AsTargetAddress(value), path);
            }
        }

        private unsafe void SaveAll(string directory)
        {
            WriteLine($"Saving all modules to {directory}");
            DacpAppDomainStoreData store = default;
            if (Dac.GetAppDomainStoreData(&store) != 0)
            {
                throw new DiagnosticsException("Unable to get AppDomain information");
            }
            ClrDataAddress[] domains = new ClrDataAddress[store.DomainCount];
            if (Dac.GetAppDomainList((uint)domains.Length, domains, null) != 0)
            {
                throw new DiagnosticsException("Unable to get array of AppDomains");
            }
            SaveDomain(store.systemDomain, directory);
            SaveDomain(store.sharedDomain, directory);
            foreach (ulong address in domains)
            {
                SaveDomain(address, directory);
            }
        }

        private unsafe void SaveDomain(ulong address, string directory)
        {
            if (address == 0)
            {
                return;
            }
            Console.CancellationToken.ThrowIfCancellationRequested();
            DacpAppDomainData domain = default;
            int hr = Dac.GetAppDomainData(address, &domain);
            if (hr != 0)
            {
                throw new DiagnosticsException($"Failed to get appdomain {Pointer(address)}, error {hr:x}");
            }

            WriteLine("--------------------------------------");
            Write($"Domain {domain.dwId}:{(domain.dwId < 10 ? " " : "")}          ");
            WriteDacAddressLink(Console, address, memory.PointerSize, "DumpDomain", Console.SupportsDml);
            WriteLine();
            if (domain.AssemblyCount == 0)
            {
                return;
            }
            ClrDataAddress[] assemblies = new ClrDataAddress[domain.AssemblyCount];
            if (Dac.GetAssemblyList(domain.AppDomainPtr, assemblies.Length, assemblies, null) != 0)
            {
                throw new DiagnosticsException("Unable to get array of Assemblies");
            }
            foreach (ulong assemblyAddress in assemblies)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                DacpAssemblyData assembly = default;
                if (Dac.GetAssemblyData(domain.AppDomainPtr, assemblyAddress, &assembly) != 0)
                {
                    WriteLine($"Unable to read assembly {Pointer(assemblyAddress)}");
                    continue;
                }
                if (assembly.isDynamic != 0 || assembly.ModuleCount == 0)
                {
                    continue;
                }
                ClrDataAddress[] moduleAddresses = new ClrDataAddress[assembly.ModuleCount];
                if (Dac.GetAssemblyModuleList(assembly.AssemblyPtr, assembly.ModuleCount, moduleAddresses, null) != 0)
                {
                    WriteLine($"Unable to get modules for assembly {Pointer(assemblyAddress)}");
                    continue;
                }
                foreach (ulong moduleAddress in moduleAddresses)
                {
                    SaveNamedModule(moduleAddress, directory);
                }
            }
        }

        private unsafe void SaveNamedModule(ulong address, string directory)
        {
            Console.CancellationToken.ThrowIfCancellationRequested();
            Write("Module ");
            WriteDacAddressLink(Console, address, memory.PointerSize, "DumpModule", Console.SupportsDml);
            WriteLine();
            DacpModuleData module = default;
            if (Dac.GetModuleData(address, &module) != 0)
            {
                WriteLine("Unable to read module");
                return;
            }
            string? name = Dac.GetModuleName(module, modules, target.OperatingSystem, memory.PointerSize);
            if (string.IsNullOrEmpty(name))
            {
                WriteLine(module.isReflection != 0 ? "Skipping module (Dynamic Module)" : "Skipping module (Unknown Module)");
                return;
            }
            string fileName = name[(name.AsSpan().LastIndexOfAny('\\', '/') + 1)..];
            if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." || fileName.Contains(':') || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                WriteLine($"Skipping module with invalid file name: {name}");
                return;
            }
            string path = Path.Combine(directory, fileName);
            try
            {
                SaveImage(AsTargetAddress(address), path);
                WriteLine($"Saved module to {path}");
            }
            catch (DiagnosticsException ex)
            {
                WriteLine(ex.Message);
            }
        }

        private unsafe void SaveImage(ulong address, string path)
        {
            IModule? image = modules.GetModuleFromAddress(address);
            ulong imageBase;
            if (image is not null)
            {
                imageBase = image.ImageBase;
            }
            else
            {
                DacpModuleData module = default;
                if (Dac.GetModuleData(AsDacAddress(address), &module) != 0)
                {
                    throw new DiagnosticsException($"{Pointer(address)} is not a Module or base address");
                }
                imageBase = AsTargetAddress(module.ilBase);
                if (imageBase == 0)
                {
                    throw new DiagnosticsException("Module does not have base address");
                }
                image = modules.GetModuleFromAddress(imageBase);
            }

            bool fileLayout = image?.IsFileLayout ?? GetFileLayout(imageBase);
            try
            {
                using Stream source = memory.CreateMemoryStream(imageBase, int.MaxValue);
                using PEReader reader = new(source, fileLayout ? PEStreamOptions.LeaveOpen : PEStreamOptions.LeaveOpen | PEStreamOptions.IsLoadedImage);
                PEHeaders headers = reader.PEHeaders;
                if (headers.PEHeader is not PEHeader header || header.SizeOfHeaders <= 0)
                {
                    throw new BadImageFormatException("Missing PE image headers.");
                }
                string destination = Path.GetFullPath(path);
                string destinationDirectory = Path.GetDirectoryName(destination)
                    ?? throw new DiagnosticsException($"Invalid destination path: {path}");
                string temporary = Path.Combine(destinationDirectory, Path.GetRandomFileName());
                bool created = false;
                try
                {
                    using (FileStream output = new(temporary, FileMode.CreateNew, FileAccess.Write))
                    {
                        created = true;
                        WriteLine($"{headers.SectionHeaders.Length} sections in file");
                        byte[] buffer = new byte[4096];
                        CopyRegion(0, 0, header.SizeOfHeaders);
                        int index = 0;
                        foreach (SectionHeader section in headers.SectionHeaders)
                        {
                            WriteLine($"section {index++} - VA={section.VirtualAddress:x}, VASize={section.VirtualSize:x}, FileAddr={section.PointerToRawData:x}, FileSize={section.SizeOfRawData:x}");
                            if (section.SizeOfRawData != 0)
                            {
                                CopyRegion(fileLayout ? section.PointerToRawData : section.VirtualAddress, section.PointerToRawData, section.SizeOfRawData);
                            }
                        }

                        void CopyRegion(int sourceOffset, int destinationOffset, int length)
                        {
                            if (sourceOffset < 0 || destinationOffset < 0 || length < 0 ||
                                (long)sourceOffset + length > source.Length || (long)destinationOffset + length > int.MaxValue)
                            {
                                throw new BadImageFormatException("Invalid PE section bounds.");
                            }
                            source.Position = sourceOffset;
                            output.Position = destinationOffset;
                            while (length > 0)
                            {
                                Console.CancellationToken.ThrowIfCancellationRequested();
                                int count = source.Read(buffer, 0, Math.Min(buffer.Length, length));
                                if (count == 0)
                                {
                                    throw new DiagnosticsException($"Fail to read memory at {Pointer(imageBase + (ulong)source.Position)}");
                                }
                                output.Write(buffer, 0, count);
                                length -= count;
                            }
                        }
                    }
                    File.Move(temporary, destination, overwrite: true);
                    created = false;
                }
                finally
                {
                    if (created)
                    {
                        File.Delete(temporary);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new DiagnosticsException($"Unable to save module to {path}: {ex.Message}", ex);
            }
        }

        private bool GetFileLayout(ulong address)
        {
            _regions ??= Services.GetService<IMemoryRegionService>()?.EnumerateRegions().ToArray() ?? [];
            IMemoryRegion? region = Array.Find(_regions, region => address >= region.Start && address < region.End);
            return region?.Type switch
            {
                MemoryRegionType.MEM_IMAGE => false,
                MemoryRegionType.MEM_MAPPED or MemoryRegionType.MEM_PRIVATE => true,
                _ => throw new DiagnosticsException($"Failed to retrieve layout for module at {Pointer(address)}"),
            };
        }

        private string Pointer(ulong address) => FormatDacAddress(address, memory.PointerSize, upperCase: true);
    }
}
