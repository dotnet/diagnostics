// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace SOS.Hosting
{
    /// <summary>
    /// Resolves an exact managed instruction address to a source line through the selected DAC.
    /// </summary>
    public sealed class ManagedSourceLineService(RuntimeWrapper runtime, IRuntime runtimeInfo, ITarget target, IMemoryService memory, ISymbolService symbols, IServiceProvider services)
    {
        private const uint DynamicModuleFlag = 1;
        private const uint GetModuleDataRequest = 0xf0000001;
        private const uint PeFileExtent = 0;

        private struct ModuleExtent
        {
            public ClrDataAddress BaseAddress;
            public uint Length;
            public uint Type;
        }

        public bool SourceLinesEnabled => target.Host.HostType != HostType.DbgEng || services.GetRequiredService<SOSHost>().SourceLinesEnabled;

        public unsafe bool TryGetSourceLine(ulong instructionPointer, out string fileName, out int line)
        {
            fileName = null;
            line = 0;
            ClrDataAddress ip = ToClrDataAddress(instructionPointer, memory.PointerSize);
            uint flags = 0;
            if (!DacMethodLocation.TryGetILLocation(runtime, ip, runtimeInfo.RuntimeVersion, out IXCLRDataModule module, out uint token, out uint offset) ||
                module.GetFlags(&flags) != 0 || (flags & DynamicModuleFlag) != 0)
            {
                return false;
            }

            ISymbolFile pdb = OpenPortableSymbols(module);
            if (pdb is not null)
            {
                using IDisposable lease = pdb as IDisposable;
                return pdb.GetSourceLineByILOffset((int)token, offset, out line, out fileName) && line != 0;
            }

            return OperatingSystem.IsWindows() &&
                services.GetRequiredService<SOSHost>().TryGetClassicSourceLine(module, token, offset, out fileName, out line);
        }

        private unsafe ISymbolFile OpenPortableSymbols(IXCLRDataModule module)
        {
            DacpGetModuleData data = default;
            const uint FileNameCapacity = 1024;
            char* path = stackalloc char[(int)FileNameCapacity];
            path[0] = '\0';
            uint pathLength = 0;
            if (module.GetFileName(FileNameCapacity, &pathLength, path) < 0)
            {
                return null;
            }
            if (module.Request(GetModuleDataRequest, 0, null, (uint)sizeof(DacpGetModuleData), (byte*)&data) < 0 &&
                (!OperatingSystem.IsWindows() || !TryGetPeFileExtent(module, out data)))
            {
                return null;
            }
            if (data.LoadedPESize > uint.MaxValue || data.InMemoryPdbSize > uint.MaxValue)
            {
                return null;
            }

            path[FileNameCapacity - 1] = '\0';
            return SymbolServiceWrapper.OpenModuleSymbols(symbols, memory, new string(path), data.IsFileLayout != 0,
                ToTargetAddress(data.LoadedPEAddress, memory.PointerSize), (uint)data.LoadedPESize,
                ToTargetAddress(data.InMemoryPdbAddress, memory.PointerSize), (uint)data.InMemoryPdbSize);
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
