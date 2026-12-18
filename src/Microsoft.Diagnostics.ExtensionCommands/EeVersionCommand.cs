// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.FileFormats;
using Microsoft.FileFormats.PE;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "eeversion", Aliases = new[] { "EEVersion" }, Help = "Displays information about the runtime and SOS versions.")]
public sealed class EeVersionCommand(IServiceProvider services) : CommandBase(services)
{
    public override void Invoke()
    {
        IRuntime runtimeInfo = Services.GetService<IRuntime>();
        RuntimeWrapper runtime = Services.GetService<RuntimeWrapper>();
        if (runtimeInfo is null || runtime is null)
        {
            string runtimeName = OperatingSystem.IsWindows() ? "coreclr.dll or clr.dll or libcoreclr.so" :
                OperatingSystem.IsMacOS() ? "libcoreclr.dylib" : "libcoreclr.so";
            throw new DiagnosticsException($"Failed to find runtime module ({runtimeName}), 0x80004002\n" +
                "Extension commands need it in order to have something to do.\n" +
                "For more information see https://go.microsoft.com/fwlink/?linkid=2135652");
        }

        int hr = runtime.GetSosDac(out ISOSDacInterface dac);
        if (hr < 0)
        {
            string dacName = runtimeInfo.RuntimeType == RuntimeType.Desktop ? "mscordacwks.dll" :
                OperatingSystem.IsWindows() ? "mscordaccore.dll" :
                OperatingSystem.IsMacOS() ? "libmscordaccore.dylib" : "libmscordaccore.so";
            WriteLine($"Failed to load data access module ({dacName}), 0x{hr:x8}");
            WriteLine("Some functionality may be impaired");
        }

        IModule module = runtimeInfo.RuntimeModule;
        Version version = runtimeInfo.RuntimeVersion;
        bool hasFileVersion = false;
        bool debug = false;
        if (module.Services.GetService<IModuleVersionInfo>()?.TryGetFileVersion(out VS_FIXEDFILEINFO fileInfo) == true)
        {
            hasFileVersion = true;
            uint ms = fileInfo.dwFileVersionMS;
            uint ls = fileInfo.dwFileVersionLS;
            version = ms == uint.MaxValue || (ms == 0 && ls == 0) ? null : new((int)(ms >> 16), (int)(ms & 0xFFFF), (int)(ls >> 16), (int)(ls & 0xFFFF));
            debug = (fileInfo.dwFileFlags & VS_FF.DEBUG) != 0;
        }
        if (version is not null)
        {
            string compatibility = version is { Major: 4, Minor: 700 } ? " (3.x runtime)" : "";
            string build = hasFileVersion && runtimeInfo.Target.OperatingSystem == OSPlatform.Windows
                ? debug ? " checked or debug build" : GetRuntimeBuild(module)
                : "";
            WriteLine($"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}.{Math.Max(version.Revision, 0)}{compatibility}{build}");
            string versionString = module.GetVersionString();
            if (!string.IsNullOrEmpty(versionString))
            {
                WriteLine(versionString);
            }
        }

        if (dac is not null)
        {
            WriteGcMode(dac);
        }

        string? sosVersion = GetSosVersionDisplayText();
        if (sosVersion is not null)
        {
            WriteLine($"SOS Version: {sosVersion}");
        }
        if (hr < 0)
        {
            throw new DiagnosticsException(string.Empty);
        }
    }

    private static string? GetSosVersionDisplayText()
    {
        Assembly assembly = typeof(EeVersionCommand).Assembly;
        if (OperatingSystem.IsWindows())
        {
            string? fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            if (!string.IsNullOrEmpty(fileVersion))
            {
#if DEBUG
                const string build = "debug";
#else
                const string build = "retail";
#endif
                return $"{fileVersion} {build} build";
            }
        }
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
    }

    private static string GetRuntimeBuild(IModule module)
    {
        PEFile pe = module.Services.GetService<PEFile>();
        if (pe is not null)
        {
            try
            {
                if (pe.ImageDataDirectory.Count > (int)ImageDirectoryEntry.Debug)
                {
                    ImageDataDirectory debug = pe.ImageDataDirectory[(int)ImageDirectoryEntry.Debug];
                    uint entrySize = pe.FileReader.SizeOf<ImageDebugDirectory>();
                    for (ulong offset = 0; debug.VirtualAddress != 0 && offset < debug.Size; offset += entrySize)
                    {
                        if (pe.RelativeVirtualAddressReader.Read<ImageDebugDirectory>(debug.VirtualAddress + offset).Type == ImageDebugType.Bbt)
                        {
                            return " retail";
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidVirtualAddressException or BadInputFormatException)
            {
                Trace.TraceWarning($"Unable to read runtime build information: {ex.Message}");
            }
        }
        return " free";
    }

    private unsafe void WriteGcMode(ISOSDacInterface dac)
    {
        DacpGcHeapData heap = default;
        if (dac.GetGCHeapData(&heap) != 0)
        {
            WriteLine("GC Heap not initialized, so GC mode is not determined yet.");
        }
        else if (heap.bServerMode != 0)
        {
            WriteLine($"Server mode with {heap.HeapCount} gc heaps");
            int mode;
            if (dac is ISOSDacInterface16 dac16 && dac16.GetGCDynamicAdaptationMode(&mode) == 0)
            {
                WriteLine($"DATAS {mode} ");
            }
        }
        else
        {
            WriteLine("Workstation mode");
        }

        int hr = dac.GetGCHeapData(&heap);
        if (hr != 0)
        {
            WriteLine($"GetGcStructuresValid: request heap data FAILED {hr:x8}");
        }
        if (hr != 0 || heap.bGcStructuresValid == 0)
        {
            WriteLine("In plan phase of garbage collection");
        }
    }
}
