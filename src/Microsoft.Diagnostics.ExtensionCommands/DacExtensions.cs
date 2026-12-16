// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal static class DacExtensions
{
    public static bool TryGetMetaDataImport(this ISOSDacInterface dac, ClrDataAddress moduleAddress, [NotNullWhen(true)] out IMetaDataImport? metadata)
    {
        if (dac.TryGetClrModule(moduleAddress, out IXCLRDataModule? module) && module is IMetaDataImport import)
        {
            metadata = import;
            return true;
        }

        metadata = null;
        return false;
    }

    public static bool TryGetInstanceFieldAddress(this ISOSDacInterface dac, IMemoryService memory, ulong address, ulong methodTable, string name, out ulong field, bool searchParents)
    {
        HashSet<ulong>? visited = searchParents ? new() : null;
        while (methodTable != 0 && (visited is null || visited.Add(methodTable)))
        {
            if (TryGetDeclaredInstanceFieldAddress(dac, memory, address, methodTable, name, out field, out ulong parent))
            {
                return true;
            }
            methodTable = searchParents ? parent : 0;
        }
        field = 0;
        return false;
    }

    public static unsafe string? GetAssemblyName(this ISOSDacInterface dac, ulong address) =>
        ReadDacString((count, buffer, needed) => dac.GetAssemblyName(address, count, buffer, needed));

    public static unsafe string? GetAppDomainName(this ISOSDacInterface dac, ulong address) =>
        ReadDacString((count, buffer, needed) => dac.GetAppDomainName(address, count, buffer, needed));

    public static unsafe string? GetMethodName(this ISOSDacInterface dac, ClrDataAddress method) =>
        ReadDacString((count, buffer, needed) => dac.GetMethodDescName(method, count, buffer, needed));

    public static unsafe string? GetMethodTableName(this ISOSDacInterface dac, ulong methodTable) =>
        ReadDacString((count, buffer, needed) => dac.GetMethodTableName(methodTable, count, buffer, needed));

    public static unsafe string? GetJitHelperFunctionName(this ISOSDacInterface dac, ClrDataAddress ip) =>
        ComStringHelpers.ReadComUtf8String((count, buffer, needed) => dac.GetJitHelperFunctionName(ip, count, buffer, needed));

    public static unsafe string GetObjectTypeName(this ISOSDacInterface dac, ulong address, int pointerSize)
    {
        DacpObjectData data = default;
        if (dac.GetObjectData(ToClrDataAddress(address, pointerSize), &data) < 0)
        {
            return "<error>";
        }
        if (data.ObjectType == DacpObjectType.OBJ_FREE)
        {
            return "Free";
        }

        ulong methodTable = data.MethodTable & ~(ulong)(pointerSize - 1);
        DacpUsefulGlobalsData globals = default;
        bool array = methodTable != 0 && data.ElementTypeHandle != 0 &&
            dac.GetUsefulGlobals(&globals) >= 0 && methodTable == globals.ArrayMethodTable;
        if (array)
        {
            methodTable = data.ElementTypeHandle;
        }

        string name = dac.GetMethodTableName(methodTable);
        return name is not null ? (array ? name + "[]" : name) : "<error>";
    }

    public static unsafe string? GetModuleName(this ISOSDacInterface dac, ClrDataAddress moduleAddress, IModuleService modules, OSPlatform targetOS, int pointerSize)
    {
        DacpModuleData module = default;
        return dac.GetModuleData(moduleAddress, &module) == 0
            ? dac.GetModuleName(module, modules, targetOS, pointerSize)
            : null;
    }

    public static unsafe string? GetModuleSimpleName(this ISOSDacInterface dac, ClrDataAddress moduleAddress) =>
        dac.TryGetClrModule(moduleAddress, out IXCLRDataModule? dataModule)
            ? ReadDacString((count, buffer, needed) => dataModule.GetName(count, needed, buffer))
            : null;

    public static unsafe string? GetModuleName(this ISOSDacInterface dac, DacpModuleData module, IModuleService modules, OSPlatform targetOS, int pointerSize)
    {
        if (module.PEAssembly == 0)
        {
            return null;
        }

        ClrDataAddress imageBase = 0;
        if (dac.GetPEFileBase(module.PEAssembly, &imageBase) >= 0)
        {
            string? peFileName = ReadDacString((count, buffer, needed) => dac.GetPEFileName(module.PEAssembly, count, buffer, needed));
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

        if (dac.TryGetClrModule(module.Address, out IXCLRDataModule? dataModule))
        {
            string? fileName = ReadDacString((count, buffer, needed) => dataModule.GetFileName(count, needed, buffer));
            if (!string.IsNullOrEmpty(fileName))
            {
                return fileName;
            }
        }

        return null;
    }

    public static bool TryGetClrModule(this ISOSDacInterface dac, ClrDataAddress moduleAddress, [NotNullWhen(true)] out IXCLRDataModule? module)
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

    public static unsafe bool TryGetModuleAddress(this IXCLRDataModule module, out ClrDataAddress moduleAddress)
    {
        const uint GetModulePtrRequest = 0xf0000000; // DACDATAMODULEPRIV_REQUEST_GET_MODULEPTR
        DacpGetModuleAddress data = default;
        if (module.Request(GetModulePtrRequest, 0, null, (uint)sizeof(DacpGetModuleAddress), (byte*)&data) >= 0)
        {
            moduleAddress = data.ModulePtr;
            return moduleAddress != 0;
        }

        moduleAddress = 0;
        return false;
    }

    public static unsafe List<ClrDataAddress> EnumerateAppDomains(this ISOSDacInterface dac)
    {
        List<ClrDataAddress> domains = [];
        DacpAppDomainStoreData storeData = default;
        if (dac.GetAppDomainStoreData(&storeData) != 0)
        {
            return domains;
        }

        if ((ulong)storeData.systemDomain != 0)
        {
            domains.Add(storeData.systemDomain);
        }
        if ((ulong)storeData.sharedDomain != 0)
        {
            domains.Add(storeData.sharedDomain);
        }

        if (storeData.DomainCount > 0)
        {
            ClrDataAddress[] appDomains = new ClrDataAddress[storeData.DomainCount];
            uint needed = 0;
            if (dac.GetAppDomainList((uint)storeData.DomainCount, appDomains, &needed) == 0)
            {
                for (int i = 0; i < Math.Min((int)needed, appDomains.Length); i++)
                {
                    domains.Add(appDomains[i]);
                }
            }
        }

        return domains;
    }

    public static unsafe List<ClrDataAddress> EnumerateAssemblies(this ISOSDacInterface dac, ClrDataAddress appDomain)
    {
        DacpAppDomainData domainData = default;
        if (dac.GetAppDomainData(appDomain, &domainData) != 0 || domainData.AssemblyCount <= 0)
        {
            return [];
        }

        ClrDataAddress[] assemblies = new ClrDataAddress[domainData.AssemblyCount];
        int needed = 0;
        if (dac.GetAssemblyList(domainData.AppDomainPtr, domainData.AssemblyCount, assemblies, &needed) != 0 || needed <= 0)
        {
            return [];
        }

        int count = Math.Min(needed, assemblies.Length);
        List<ClrDataAddress> result = new(count);
        for (int i = 0; i < count; i++)
        {
            result.Add(assemblies[i]);
        }

        return result;
    }

    public static unsafe List<ClrDataAddress> EnumerateModules(this ISOSDacInterface dac, ClrDataAddress appDomain, ClrDataAddress assembly)
    {
        DacpAssemblyData asmData = default;
        if (dac.GetAssemblyData(appDomain, assembly, &asmData) != 0 || asmData.ModuleCount == 0)
        {
            return [];
        }

        ClrDataAddress[] modules = new ClrDataAddress[asmData.ModuleCount];
        uint needed = 0;
        if (dac.GetAssemblyModuleList(asmData.AssemblyPtr, asmData.ModuleCount, modules, &needed) != 0 || needed == 0)
        {
            return [];
        }

        int count = (int)Math.Min(needed, (uint)modules.Length);
        List<ClrDataAddress> result = new(count);
        for (int i = 0; i < count; i++)
        {
            result.Add(modules[i]);
        }

        return result;
    }

    private static unsafe bool TryGetDeclaredInstanceFieldAddress(ISOSDacInterface dac, IMemoryService memory, ulong address, ulong methodTable, string name, out ulong value, out ulong parentMethodTable)
    {
        value = 0;
        parentMethodTable = 0;
        DacpMethodTableData type = default;
        DacpMethodTableFieldData fields = default;
        if (dac.GetMethodTableData(methodTable, &type) != 0 || dac.GetMethodTableFieldData(methodTable, &fields) != 0)
        {
            return false;
        }
        parentMethodTable = type.parentMethodTable;
        DacpMethodTableFieldData parent = default;
        if (type.parentMethodTable != 0 && dac.GetMethodTableFieldData(type.parentMethodTable, &parent) != 0)
        {
            return false;
        }
        if (!dac.TryGetMetaDataImport(type.module, out IMetaDataImport metadata))
        {
            return false;
        }
        ulong fieldAddress = fields.FirstField;
        int count = fields.wNumInstanceFields - parent.wNumInstanceFields + fields.wNumStaticFields;
        for (int i = 0; i < count && fieldAddress != 0; i++)
        {
            DacpFieldDescData field = default;
            if (dac.GetFieldDescData(fieldAddress, &field) != 0)
            {
                break;
            }
            if (field.bIsStatic == 0 && metadata.TryGetFieldProps(field.mb | 0x04000000, out string fieldName, out _) && fieldName == name)
            {
                value = address + (uint)memory.PointerSize + field.dwOffset;
                return true;
            }
            fieldAddress = field.NextField;
        }
        return false;
    }
}
