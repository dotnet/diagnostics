// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.ExtensionCommands.Output;
using Microsoft.Diagnostics.Runtime;
using RuntimeInfo = Microsoft.Diagnostics.DebugServices.Implementation.RuntimeInfo;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    public static class CommandFormatHelpers
    {
        public const string DacTableExport = "g_dacTable";
        public const string DebugHeaderExport = "DotNetRuntimeDebugHeader";
        public const string ContractDescriptorExport = "DotNetRuntimeContractDescriptor";

        public static void DisplaySettingService(this CommandBase command)
        {
            ISettingsService settingsService = command.Services.GetService<ISettingsService>() ?? throw new DiagnosticsException("Settings service required");
            command.Console.WriteLine("Settings:");
            command.Console.WriteLine($"-> Use cDAC: {settingsService.CDacLoadPolicy switch { CDacLoadPolicy.OnlyUseCDac => "true", CDacLoadPolicy.UseLegacyDac => "false", _ => "prefer" }}");
            command.Console.WriteLine($"-> DAC signature verification check enabled: {settingsService.DacSignatureVerificationEnabled}");
            command.Console.WriteLine($"-> Minidump safe mode enabled: {settingsService.MinidumpSafeModeEnabled}");
            IDiagnosticLoggingService loggingService = command.Services.GetService<IDiagnosticLoggingService>();
            if (loggingService is not null)
            {
                command.Console.WriteLine($"-> Internal diagnostic logging enabled: {loggingService.IsEnabled}");
            }
        }

        /// <summary>
        /// Displays the special diagnostics info header memory block (.NET Core 8 or later on Linux/MacOS)
        /// </summary>
        public static void DisplaySpecialInfo(this CommandBase command, string indent = "")
        {
            ITarget target = command.Services.GetService<ITarget>() ?? throw new DiagnosticsException("Dump or live session target required");
            if (target.OperatingSystem != OSPlatform.Windows)
            {
                ulong matchedAddress = 0;
                SpecialDiagInfoHeader info = default;
                bool valid = false;
                foreach (ulong candidate in SpecialDiagInfoHeader.GetCandidateAddresses(command.Services))
                {
                    if (SpecialDiagInfoHeader.TryRead(command.Services, candidate, out info))
                    {
                        matchedAddress = candidate;
                        if (info.IsValid)
                        {
                            valid = true;
                            break;
                        }
                    }
                }

                if (matchedAddress == 0)
                {
                    // Couldn't read at any candidate address — display the primary one with NONE.
                    ulong primary = SpecialDiagInfoHeader.GetAddress(command.Services);
                    command.Console.WriteLine($"{indent}SpecialDiagInfoHeader   : {primary:X16} <NONE>");
                    return;
                }

                command.Console.Write($"{indent}SpecialDiagInfoHeader   : {matchedAddress:X16}");
                command.Console.WriteLine(valid ? "" : " <INVALID>");
                command.Console.WriteLine($"{indent}    Signature:              {info.Signature}");
                command.Console.WriteLine($"{indent}    Version:                {info.Version}");
                command.Console.WriteLine($"{indent}    ExceptionRecordAddress: {info.ExceptionRecordAddress:X16}");
                command.Console.WriteLine($"{indent}    RuntimeBaseAddress:     {info.RuntimeBaseAddress:X16}");

                if (valid && info.Version >= SpecialDiagInfoHeader.SPECIAL_DIAGINFO_RUNTIME_BASEADDRESS && info.RuntimeBaseAddress != 0)
                {
                    IModule runtimeModule = command.Services.GetService<IModuleService>().GetModuleFromBaseAddress(info.RuntimeBaseAddress);
                    if (runtimeModule != null)
                    {
                        command.DisplayRuntimeExports(runtimeModule, error: true, indent + "    ");
                    }
                }
            }
        }

        /// <summary>
        /// Display the module's resources. The ClrDebugResource is pretty formatted.
        /// </summary>
        /// <exception cref="DiagnosticsException"></exception>
        public static void DisplayResources(this CommandBase command, IModule module, bool all, string indent)
        {
            if (module.IsPEImage)
            {
                command.Console.WriteLine($"{indent}Resources:");
                IDataReader reader = command.Services.GetService<IDataReader>() ?? throw new DiagnosticsException("IDataReader service required");
                IResourceNode resourceRoot = ModuleInfo.TryCreateResourceRoot(reader, module.ImageBase, module.ImageSize, module.IsFileLayout.GetValueOrDefault(false));
                if (resourceRoot != null)
                {
                    foreach (IResourceNode child in resourceRoot.Children)
                    {
                        DisplayResources(command.Console, child, all, indent + "    ");
                    }
                }
            }
        }

        private static void DisplayResources(IConsoleService console, IResourceNode resourceNode, bool all, string indent)
        {
            if (resourceNode.Name.StartsWith("CLRDEBUGINFO"))
            {
                console.WriteLine($"{indent}Name: {resourceNode.Name}");
                IResourceNode node = resourceNode.Children.FirstOrDefault();
                if (node is not null)
                {
                    ClrDebugResource clrDebugResource = node.Read<ClrDebugResource>(0);
                    console.WriteLine($"{indent}    Size:           {node.Size:X8}");
                    console.WriteLine($"{indent}    Version:        {clrDebugResource.dwVersion:X8}");
                    console.WriteLine($"{indent}    Signature:      {clrDebugResource.signature}");
                    console.WriteLine($"{indent}    DacTimeStamp:   {clrDebugResource.dwDacTimeStamp:X8}");
                    console.WriteLine($"{indent}    DacSizeOfImage: {clrDebugResource.dwDacSizeOfImage:X8}");
                    console.WriteLine($"{indent}    DbiTimeStamp:   {clrDebugResource.dwDbiTimeStamp:X8}");
                    console.WriteLine($"{indent}    DbiSizeOfImage: {clrDebugResource.dwDbiSizeOfImage:X8}");
                }
            }
            else
            {
                if (all)
                {
                    console.WriteLine($"{indent}Name: {resourceNode.Name}");
                    int size = resourceNode.Size;
                    if (size > 0)
                    {
                        console.WriteLine($"{indent}Size: {size:X8}");
                    }
                    indent += "    ";
                }
                foreach (IResourceNode child in resourceNode.Children)
                {
                    DisplayResources(console, child, all, indent);
                }
            }
        }

        /// <summary>
        /// Displays the module's special runtime exports
        /// </summary>
        public static void DisplayRuntimeExports(this CommandBase command, IModule module, bool error, string indent)
        {
            bool header = false;
            IConsoleService Console()
            {
                if (!header)
                {
                    header = true;
                    command.Console.WriteLine($"{indent}Exports:");
                    indent += "    ";
                }
                return command.Console;
            }
            // Print the runtime info (.NET Core single-file)
            IExportSymbols symbols = module.Services.GetService<IExportSymbols>();
            if (symbols != null && symbols.TryGetSymbolAddress(RuntimeInfo.RUNTIME_INFO_SYMBOL, out ulong infoAddress))
            {
                Console().Write($"{indent}{RuntimeInfo.RUNTIME_INFO_SYMBOL}: {infoAddress:X16}");
                if (RuntimeInfo.TryRead(command.Services, infoAddress, out RuntimeInfo info))
                {
                    bool validVersion = info.TryReadVersion(command.Services, infoAddress, out Version runtimeVersion);
                    Console().WriteLine(info.IsValid && validVersion ? "" : " <INVALID>");
                    Console().WriteLine($"{indent}    Signature:            {info.Signature}");
                    Console().WriteLine($"{indent}    Version:              {info.Version}");
                    Console().WriteLine($"{indent}    RuntimeModuleIndex:   {info.RawRuntimeModuleIndex.ToHex()}");
                    Console().WriteLine($"{indent}    DacModuleIndex:       {info.RawDacModuleIndex.ToHex()}");
                    Console().WriteLine($"{indent}    DbiModuleIndex:       {info.RawDbiModuleIndex.ToHex()}");
                    if (module.IsPEImage)
                    {
                        Console().WriteLine($"{indent}    RuntimePEIndex:       {info.RuntimePEIIndex.timeStamp:X8}/{info.RuntimePEIIndex.fileSize:X}");
                        Console().WriteLine($"{indent}    DacPEIndex:           {info.DacPEIndex.timeStamp:X8}/{info.DacPEIndex.fileSize:X}");
                        Console().WriteLine($"{indent}    DbiPEIndex:           {info.DbiPEIndex.timeStamp:X8}/{info.DbiPEIndex.fileSize:X}");
                    }
                    else
                    {
                        Console().WriteLine($"{indent}    RuntimeBuildId:       {info.RuntimeBuildId.ToHex()}");
                        Console().WriteLine($"{indent}    DacBuildId:           {info.DacBuildId.ToHex()}");
                        Console().WriteLine($"{indent}    DbiBuildId:           {info.DbiBuildId.ToHex()}");
                    }
                    Console().WriteLine($"{indent}    RuntimeVersion:       {runtimeVersion?.ToString() ?? "<none>"}");
                }
                else
                {
                    Console().WriteLine(" <NONE>");
                }
            }
            else if (error)
            {
                Console().WriteLine($"{indent}{RuntimeInfo.RUNTIME_INFO_SYMBOL}: <NO SYMBOL>");
            }

            // Print the Windows runtime engine metrics (.NET Core and .NET Framework)
            ITarget target = command.Services.GetService<ITarget>() ?? throw new DiagnosticsException("Dump or live session target required");
            if (target.OperatingSystem == OSPlatform.Windows)
            {
                if (symbols != null && symbols.TryGetSymbolAddress(ClrEngineMetrics.Symbol, out ulong metricsAddress))
                {
                    Console().Write($"{indent}{ClrEngineMetrics.Symbol}: {metricsAddress:X16}");
                    if (ClrEngineMetrics.TryRead(command.Services, metricsAddress, out ClrEngineMetrics metrics))
                    {
                        Console().WriteLine();
                        Console().WriteLine($"{indent}    Size:                 {metrics.Size} (0x{metrics.Size:X2})");
                        Console().WriteLine($"{indent}    DbiVersion:           {metrics.DbiVersion}");
                        Console().WriteLine($"{indent}    ContinueStartupEvent: {((ulong)metrics.ContinueStartupEvent):X16}");
                    }
                    else
                    {
                        Console().WriteLine(" <NONE>");
                    }
                }
                else if (error)
                {
                    Console().WriteLine($"{indent}{ClrEngineMetrics.Symbol}: <NO SYMBOL>");
                }
            }

            // Print the DAC table address (g_dacTable)
            if (symbols != null && symbols.TryGetSymbolAddress(DacTableExport, out ulong dacTableAddress))
            {
                Console().WriteLine($"{indent}{DacTableExport}: {dacTableAddress:X16}");
            }
            else if (error)
            {
                Console().WriteLine($"{indent}{DacTableExport}: <NO SYMBOL>");
            }

            // Print the Native AOT contract data address (DotNetRuntimeDebugHeader)
            if (symbols != null && symbols.TryGetSymbolAddress(DebugHeaderExport, out ulong debugHeaderAddress))
            {
                Console().WriteLine($"{indent}{DebugHeaderExport}: {debugHeaderAddress:X16}");
            }
            else if (error)
            {
                Console().WriteLine($"{indent}{DebugHeaderExport}: <NO SYMBOL>");
            }

            // Print the CDAC contract data address (DotNetRuntimeContractDescriptor)
            if (symbols != null && symbols.TryGetSymbolAddress(ContractDescriptorExport, out ulong contractDescriptorAddress))
            {
                Console().WriteLine($"{indent}{ContractDescriptorExport}: {contractDescriptorAddress:X16}");
            }
            else if (error)
            {
                Console().WriteLine($"{indent}{ContractDescriptorExport}: <NO SYMBOL>");
            }
        }
    }
}
