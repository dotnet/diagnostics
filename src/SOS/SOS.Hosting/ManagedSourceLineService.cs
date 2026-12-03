// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static Microsoft.Diagnostics.DataContractReader.Legacy.CLRDataILOffsetMarker;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace SOS.Hosting
{
    /// <summary>
    /// Resolves managed instruction addresses to source lines through the selected DAC.
    /// </summary>
    public sealed class ManagedSourceLineService(RuntimeWrapper runtime, IRuntime runtimeInfo, ITarget target, IMemoryService memory, ISymbolService symbols, IServiceProvider services) : IDisposable
    {
        private const uint DynamicModuleFlag = 1;
        private const uint GetModuleDataRequest = 0xf0000001;
        private const uint PeFileExtent = 0;

        private readonly Dictionary<ulong, ISymbolFile?> _symbolCache = [];

        private struct ModuleExtent
        {
            public ClrDataAddress BaseAddress;
            public uint Length;
            public uint Type;
        }

        public bool SourceLinesEnabled => target.Host.HostType != HostType.DbgEng || services.GetRequiredService<SOSHost>().SourceLinesEnabled;

        public void Dispose()
        {
            foreach (ISymbolFile? pdb in _symbolCache.Values)
            {
                (pdb as IDisposable)?.Dispose();
            }
            _symbolCache.Clear();
        }

        public bool TryGetSourceLine(ulong instructionPointer, [NotNullWhen(true)] out string? fileName, out int line)
        {
            fileName = null;
            line = 0;
            ClrDataAddress ip = ToClrDataAddress(instructionPointer, memory.PointerSize);
            return TryGetMethodInstance(ip, out IXCLRDataMethodInstance? method) &&
                TryGetSourceLine(method, ip, out fileName, out line);
        }

        public unsafe bool TryGetSourceLineForReturnAddress(ulong returnAddress, [NotNullWhen(true)] out string? fileName, out int line)
        {
            fileName = null;
            line = 0;
            ClrDataAddress ip = ToClrDataAddress(returnAddress, memory.PointerSize);
            if (!TryGetMethodInstance(ip, out IXCLRDataMethodInstance? method))
            {
                return false;
            }

            uint adjustment = target.Architecture switch
            {
                Architecture.X86 or Architecture.X64 => 1,
                Architecture.Arm => 2,
                Architecture.Arm64 or (Architecture)6 /* LoongArch64 */ or (Architecture)9 /* RiscV64 */ => 4,
                _ => throw new PlatformNotSupportedException($"Unsupported architecture: {target.Architecture}"),
            };

            // Resolve the method before moving a return address back to its call site.
            ClrDataAddress sourceIp = ip;
            ClrDataAddress start = default;
            if (method.GetRepresentativeEntryAddress(&start) == 0 && ip >= start && (ulong)ip - (ulong)start >= adjustment)
            {
                sourceIp = (ulong)ip - adjustment;
            }

            return TryGetSourceLine(method, sourceIp, out fileName, out line);
        }

        private unsafe bool TryGetSourceLine(IXCLRDataMethodInstance method, ClrDataAddress ip, [NotNullWhen(true)] out string? fileName, out int line)
        {
            fileName = null;
            line = 0;
            DacComNullableByRef<IXCLRDataModule> moduleRef = new(isNullRef: false);
            uint token = 0;
            uint flags = 0;
            if (!TryGetILOffset(method, ip, runtimeInfo.RuntimeVersion, out uint offset) ||
                method.GetTokenAndScope(&token, moduleRef) != 0 ||
                moduleRef.Interface is not IXCLRDataModule module ||
                module.GetFlags(&flags) != 0 || (flags & DynamicModuleFlag) != 0)
            {
                return false;
            }

            if (!TryGetModuleInfo(module, out string? modulePath, out DacpGetModuleData data, out bool fromExtent))
            {
                return false;
            }

            ulong peAddress = ToTargetAddress(data.LoadedPEAddress, memory.PointerSize);
            ulong cacheKey = peAddress != 0 ? peAddress : ToTargetAddress(data.InMemoryPdbAddress, memory.PointerSize);
            if (cacheKey == 0)
            {
                return false;
            }

            if (!_symbolCache.TryGetValue(cacheKey, out ISymbolFile? pdb))
            {
                pdb = OpenPortableSymbols(modulePath, data) ??
                    OpenClassicSymbols(module, modulePath, peAddress, (uint)data.LoadedPESize, isFileLayout: !fromExtent && data.IsFileLayout != 0);
                _symbolCache[cacheKey] = pdb;
            }

            return pdb is not null && pdb.GetSourceLineByILOffset((int)token, offset, out line, out fileName) && line != 0 && fileName is not null;
        }

        private unsafe bool TryGetMethodInstance(ClrDataAddress ip, [NotNullWhen(true)] out IXCLRDataMethodInstance? method)
        {
            method = null;
            if (runtime.GetClrDataProcess(out IXCLRDataProcess process) != 0)
            {
                return false;
            }

            ulong handle = 0;
            if (process.StartEnumMethodInstancesByAddress(ip, null, &handle) != 0)
            {
                return false;
            }

            DacComNullableByRef<IXCLRDataMethodInstance> methodRef = new(isNullRef: false);
            try
            {
                if (process.EnumMethodInstanceByAddress(&handle, methodRef) != 0)
                {
                    return false;
                }
            }
            finally
            {
                process.EndEnumMethodInstancesByAddress(handle);
            }

            method = methodRef.Interface;
            return method is not null;
        }

        private static unsafe bool TryGetILOffset(IXCLRDataMethodInstance method, ClrDataAddress ip, Version? version, out uint offset)
        {
            uint ilOffset = 0;
            bool mapped = false;
            // Before .NET 5 the direct API could succeed with the wrong offset. Newer runtimes
            // prefer it because the map can be ambiguous at a sequence point boundary.
            if ((version is null || version.Major < 5) && TryReadMap(method, out ClrDataILAddressMap[] map, out uint count))
            {
                for (int i = 0; i < count; i++)
                {
                    ClrDataILAddressMap entry = map[i];
                    if (entry.startAddress <= ip && (ip < entry.endAddress || entry.endAddress <= entry.startAddress))
                    {
                        ilOffset = entry.ilOffset;
                        mapped = true;
                        break;
                    }
                }
            }
            if (!mapped)
            {
                int hr = method.GetILOffsetsByAddress(ip, 1, null, &ilOffset);
                if (hr != 0)
                {
                    Trace.TraceInformation($"GetILOffsetsByAddress({(ulong)ip:x}) failed: {hr:x8}; looking up the first source line.");
                    ilOffset = 0;
                }
            }

            offset = 0;
            switch ((CLRDataILOffsetMarker)ilOffset)
            {
                case CLRDATA_IL_OFFSET_NO_MAPPING:
                    return false;
                case CLRDATA_IL_OFFSET_PROLOG:
                    return true;
                case CLRDATA_IL_OFFSET_EPILOG:
                    if (!TryReadMap(method, out ClrDataILAddressMap[] epilogMap, out uint epilogMapCount))
                    {
                        return false;
                    }
                    for (int i = 0; i < epilogMapCount; i++)
                    {
                        uint candidate = epilogMap[i].ilOffset;
                        if (candidate < (uint)CLRDATA_IL_OFFSET_EPILOG && candidate > offset)
                        {
                            offset = candidate;
                        }
                    }
                    return true;
                default:
                    offset = ilOffset;
                    return true;
            }
        }

        private static unsafe bool TryReadMap(IXCLRDataMethodInstance method, out ClrDataILAddressMap[] map, out uint count)
        {
            map = new ClrDataILAddressMap[16];
            uint needed = 0;
            count = 0;
            if (method.GetILAddressMap((uint)map.Length, &needed, map) != 0)
            {
                return false;
            }
            if (needed > map.Length)
            {
                if (needed > Array.MaxLength)
                {
                    return false;
                }
                map = new ClrDataILAddressMap[needed];
                if (method.GetILAddressMap((uint)map.Length, &needed, map) != 0 || needed > map.Length)
                {
                    return false;
                }
            }
            count = needed;
            return true;
        }

        private ISymbolFile? OpenPortableSymbols(string modulePath, DacpGetModuleData data) =>
            SymbolServiceWrapper.OpenModuleSymbols(symbols, memory, modulePath, data.IsFileLayout != 0,
                ToTargetAddress(data.LoadedPEAddress, memory.PointerSize), (uint)data.LoadedPESize,
                ToTargetAddress(data.InMemoryPdbAddress, memory.PointerSize), (uint)data.InMemoryPdbSize);

        private ISymbolFile? OpenClassicSymbols(IXCLRDataModule module, string modulePath, ulong peAddress, uint peSize, bool isFileLayout) =>
            OperatingSystem.IsWindows() && module is IMetaDataImport metadata
                ? ClassicPdbReader.TryOpen(services, symbols, memory, metadata, modulePath, peAddress, peSize, isFileLayout)
                : null;

        private static unsafe bool TryGetModuleInfo(IXCLRDataModule module, [NotNullWhen(true)] out string? modulePath, out DacpGetModuleData data, out bool fromExtent)
        {
            modulePath = null;
            data = default;
            fromExtent = false;

            const uint FileNameCapacity = 1024;
            char* path = stackalloc char[(int)FileNameCapacity];
            path[0] = '\0';
            uint pathLength = 0;
            if (module.GetFileName(FileNameCapacity, &pathLength, path) < 0)
            {
                return false;
            }

            DacpGetModuleData moduleData = default;
            if (module.Request(GetModuleDataRequest, 0, null, (uint)sizeof(DacpGetModuleData), (byte*)&moduleData) < 0)
            {
                if (!OperatingSystem.IsWindows() || !TryGetPeFileExtent(module, out moduleData))
                {
                    return false;
                }
                fromExtent = true;
            }

            if (moduleData.LoadedPESize > uint.MaxValue || moduleData.InMemoryPdbSize > uint.MaxValue)
            {
                return false;
            }

            path[FileNameCapacity - 1] = '\0';
            modulePath = new string(path);
            data = moduleData;
            return true;
        }

        private static unsafe bool TryGetPeFileExtent(IXCLRDataModule module, out DacpGetModuleData data)
        {
            data = default;
            ulong handle = 0;
            if (module.StartEnumExtents(&handle) != 0)
            {
                return false;
            }
            try
            {
                ModuleExtent extent = default;
                while (module.EnumExtent(&handle, &extent) == 0)
                {
                    if (extent.Type == PeFileExtent)
                    {
                        data.LoadedPEAddress = extent.BaseAddress;
                        data.LoadedPESize = extent.Length;
                        data.IsFileLayout = 1;
                        return true;
                    }
                }
                return false;
            }
            finally
            {
                module.EndEnumExtents(handle);
            }
        }
    }
}
