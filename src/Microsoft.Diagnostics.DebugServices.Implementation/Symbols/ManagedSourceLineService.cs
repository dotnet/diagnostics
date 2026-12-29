// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Resolves managed instruction addresses to source lines through the selected DAC.
/// </summary>
public sealed class ManagedSourceLineService(RuntimeWrapper runtime, IRuntime runtimeInfo, ITarget target, IMemoryService memory, ISymbolService symbols, IServiceProvider services) : IDisposable
{
    private const uint DynamicModuleFlag = 1;
    private const uint GetModuleDataRequest = 0xf0000001;
    private const uint PeFileExtent = 0;

    private readonly Dictionary<ulong, ISymbolFile?> _symbolCache = [];
    private IDisposable? _symbolChangeRegistration;

    private struct ModuleExtent
    {
        public ClrDataAddress BaseAddress;
        public uint Length;
        public uint Type;
    }

    public bool SourceLinesEnabled =>
        target.Host.HostType != HostType.DbgEng ||
        (services.GetService<INativeDebugSymbols>() is INativeDebugSymbols debugSymbols &&
            debugSymbols.GetSymbolOptions(out SYMOPT options) == 0 &&
            (options & SYMOPT.LOAD_LINES) != 0);

    public void Dispose()
    {
        _symbolChangeRegistration?.Dispose();
        _symbolChangeRegistration = null;
        ClearCache();
    }

    private void ClearCache()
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
        return runtime.GetClrDataProcess(out IXCLRDataProcess process) == 0 &&
            process.TryGetMethodInstance(ip, out IXCLRDataMethodInstance? method) &&
            TryGetSourceLine(method, ip, out fileName, out line);
    }

    public unsafe bool TryGetSourceLineForReturnAddress(ulong returnAddress, [NotNullWhen(true)] out string? fileName, out int line)
    {
        fileName = null;
        line = 0;
        ClrDataAddress ip = ToClrDataAddress(returnAddress, memory.PointerSize);
        if (runtime.GetClrDataProcess(out IXCLRDataProcess process) != 0 ||
            !process.TryGetMethodInstance(ip, out IXCLRDataMethodInstance? method))
        {
            return false;
        }

        // The first enumerated generic instance can belong to a different native code body.
        // Use the code header containing this return address for the call-site boundary.
        DacpCodeHeaderData header = default;
        if (process is ISOSDacInterface dac && dac.GetCodeHeaderData(ip, &header) == 0)
        {
            ip = GetCallSiteAddress(ip, header.MethodStart, target.Architecture);
        }

        return TryGetSourceLine(method, ip, out fileName, out line);
    }

    internal static ulong GetCallSiteAddress(ulong ip, ulong methodStart, Architecture architecture)
    {
        uint adjustment = architecture switch
        {
            Architecture.X86 or Architecture.X64 => 1,
            Architecture.Arm => 2,
            Architecture.Arm64 or (Architecture)6 /* LoongArch64 */ or (Architecture)9 /* RiscV64 */ => 4,
            _ => throw new PlatformNotSupportedException($"Unsupported architecture: {architecture}"),
        };

        return ip >= methodStart && ip - methodStart >= adjustment ? ip - adjustment : ip;
    }

    public bool TryResolveSequencePoint(IXCLRDataModule module, string filePath, int lineNumber, out uint methodToken, out uint ilOffset)
    {
        methodToken = 0;
        ilOffset = 0;
        if (!TryGetSymbolFile(module, out ISymbolFile? pdb) || pdb is null)
        {
            return false;
        }

        if (!pdb.ResolveSequencePoint(filePath, lineNumber, out int token, out int offset))
        {
            return false;
        }

        methodToken = (uint)token;
        ilOffset = (uint)offset;
        return true;
    }

    private unsafe bool TryGetSourceLine(IXCLRDataMethodInstance method, ClrDataAddress ip, [NotNullWhen(true)] out string? fileName, out int line)
    {
        fileName = null;
        line = 0;
        if (!DacMethodLocation.TryGetILLocation(method, ip, runtimeInfo.RuntimeVersion, out IXCLRDataModule? module, out uint token, out uint offset) ||
            !TryGetSymbolFile(module, out ISymbolFile? pdb) || pdb is null)
        {
            return false;
        }

        return pdb.GetSourceLineByILOffset((int)token, offset, out line, out fileName) && line != 0 && fileName is not null;
    }

    private unsafe bool TryGetSymbolFile(IXCLRDataModule module, out ISymbolFile? pdb)
    {
        pdb = null;
        uint flags = 0;
        if (module.GetFlags(&flags) != 0 || (flags & DynamicModuleFlag) != 0)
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

        if (!_symbolCache.TryGetValue(cacheKey, out pdb))
        {
            _symbolChangeRegistration ??= symbols.OnChangeEvent.Register(ClearCache);
            pdb = OpenPortableSymbols(modulePath, data) ??
                OpenClassicSymbols(module, modulePath, peAddress, (uint)data.LoadedPESize, isFileLayout: !fromExtent && data.IsFileLayout != 0);
            _symbolCache[cacheKey] = pdb;
        }

        return pdb is not null;
    }

    private ISymbolFile? OpenPortableSymbols(string modulePath, DacpGetModuleData data) =>
        OpenModuleSymbols(symbols, memory, modulePath, data.IsFileLayout != 0,
            ToTargetAddress(data.LoadedPEAddress, memory.PointerSize), (uint)data.LoadedPESize,
            ToTargetAddress(data.InMemoryPdbAddress, memory.PointerSize), (uint)data.InMemoryPdbSize);

    private static ISymbolFile? OpenModuleSymbols(ISymbolService symbols, IMemoryService memory, string assemblyPath, bool isFileLayout,
        ulong peAddress, uint peSize, ulong pdbAddress, uint pdbSize)
    {
        if (pdbAddress != 0)
        {
            Stream pdbStream = memory.CreateMemoryStream(pdbAddress, pdbSize);
            ISymbolFile? file = symbols.OpenSymbolFile(pdbStream);
            if (file is null)
            {
                pdbStream.Dispose();
            }
            return file;
        }
        if (peAddress != 0)
        {
            using Stream peStream = memory.CreateMemoryStream(peAddress, peSize);
            return symbols.OpenSymbolFile(assemblyPath, isFileLayout, peStream);
        }
        return null;
    }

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
