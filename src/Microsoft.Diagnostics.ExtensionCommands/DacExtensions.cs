// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal static class DacExtensions
    {
        public static unsafe string GetAssemblyName(this ISOSDacInterface dac, ulong address) =>
            ReadDacString((count, buffer, needed) => dac.GetAssemblyName(address, count, buffer, needed));

        public static unsafe string GetAppDomainName(this ISOSDacInterface dac, ulong address) =>
            ReadDacString((count, buffer, needed) => dac.GetAppDomainName(address, count, buffer, needed));

        public static unsafe string GetModuleName(this ISOSDacInterface dac, DacpModuleData module, IModuleService modules, OSPlatform targetOS, int pointerSize, bool fallbackToSimpleName = false)
        {
            if (module.PEAssembly != 0)
            {
                ClrDataAddress imageBase = 0;
                if (dac.GetPEFileBase(module.PEAssembly, &imageBase) >= 0)
                {
                    string peFileName = ReadDacString((count, buffer, needed) => dac.GetPEFileName(module.PEAssembly, count, buffer, needed));
                    if (!string.IsNullOrEmpty(peFileName))
                    {
                        return peFileName;
                    }

                    if (imageBase != 0 && targetOS == OSPlatform.Windows)
                    {
                        try
                        {
                            string path = modules.GetModuleFromBaseAddress(ToTargetAddress(imageBase, pointerSize)).FileName;
                            if (!string.IsNullOrEmpty(path))
                            {
                                return path;
                            }
                        }
                        catch (DiagnosticsException)
                        {
                            // The managed module need not appear in the debugger's native module list.
                        }
                    }
                }
            }
            else if (!fallbackToSimpleName)
            {
                return null;
            }

            if (dac.TryGetClrModule(module.Address, out IXCLRDataModule dataModule))
            {
                if (module.PEAssembly != 0)
                {
                    string fileName = ReadDacString((count, buffer, needed) => dataModule.GetFileName(count, needed, buffer));
                    if (!string.IsNullOrEmpty(fileName))
                    {
                        return fileName;
                    }
                }

                if (fallbackToSimpleName)
                {
                    return ReadDacString((count, buffer, needed) => dataModule.GetName(count, needed, buffer));
                }
            }

            return null;
        }

        public static bool TryGetClrModule(this ISOSDacInterface dac, ClrDataAddress moduleAddress, [NotNullWhen(true)] out IXCLRDataModule module)
        {
            DacComNullableByRef<IXCLRDataModule> modRef = new(isNullRef: false);
            if (dac.GetModule(moduleAddress, modRef) >= 0 && modRef.Interface is not null)
            {
                module = modRef.Interface;
                return true;
            }

            module = null;
            return false;
        }
    }
}
