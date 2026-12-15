// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    [GeneratedComClass]
    internal sealed unsafe partial class DataTargetWrapper :
        ICLRDataTarget2,            // DAC/cDAC target memory, thread context, module base, and remote allocation (inherits ICLRDataTarget)
        ICLRDataTarget4,            // Virtual stack unwinding for DAC/cDAC and DBI (shares IID with ICorDebugDataTarget4)
        ICLRMetadataLocator,        // Supplies PE metadata buffers to DAC/cDAC when not mapped in target memory
        ICLRRuntimeLocator,         // Provides the target runtime module base address to DAC/cDAC
        ICLRContractLocator,        // Provides the cDAC contract descriptor address to dbgshim/cDAC
        ICLRSymbolProvider,         // Resolves native runtime symbol names, addresses, and field offsets for DAC/cDAC
        ICorDebugMutableDataTarget, // DBI target platform, memory read/write, and thread context (inherits ICorDebugDataTarget)
        ICorDebugMetaDataLocator    // Locates on-disk metadata files for DBI
    {
        // For ClrMD's magic hand shake
        private const ulong MagicCallbackConstant = 0x43;

        private readonly IRuntime _runtime;
        private readonly ITarget _target;
        private readonly IContextService _contextService;
        private readonly ISymbolService _symbolService;
        private readonly IMemoryService _memoryService;
        private readonly IThreadService _threadService;
        private readonly IModuleService _moduleService;
        private readonly IThreadUnwindService _threadUnwindService;
        private readonly IRemoteMemoryService _remoteMemoryService;
        private readonly IClrSymbolProvider _symbolProvider;
        private readonly ulong _ignoreAddressBitsMask;

        public DataTargetWrapper(IServiceProvider services, IRuntime runtime)
        {
            Debug.Assert(services != null);
            Debug.Assert(runtime != null);
            _runtime = runtime;
            _target = runtime.Target;
            _contextService = services.GetService<IContextService>();
            _symbolService = services.GetService<ISymbolService>();
            _memoryService = services.GetService<IMemoryService>();
            _threadService = services.GetService<IThreadService>();
            _threadUnwindService = services.GetService<IThreadUnwindService>();
            _moduleService = services.GetService<IModuleService>();
            _remoteMemoryService = services.GetService<IRemoteMemoryService>();
            _symbolProvider = services.GetService<IClrSymbolProvider>();
            _ignoreAddressBitsMask = _memoryService.SignExtensionMask();
        }

        #region ICLRDataTarget

        int ICLRDataTarget.GetMachineType(uint* machineType)
        {
            Debug.Assert(_target != null);
            IMAGE_FILE_MACHINE machine = _target.Architecture switch
            {
                Architecture.X64 => IMAGE_FILE_MACHINE.AMD64,
                Architecture.X86 => IMAGE_FILE_MACHINE.I386,
                Architecture.Arm => IMAGE_FILE_MACHINE.ARMNT,
                Architecture.Arm64 => IMAGE_FILE_MACHINE.ARM64,
                (Architecture)6 /* Architecture.LoongArch64 */ => IMAGE_FILE_MACHINE.LOONGARCH64,
                (Architecture)9 /* Architecture.RiscV64 */ => IMAGE_FILE_MACHINE.RISCV64,
                _ => IMAGE_FILE_MACHINE.UNKNOWN,
            };
            NativeInteropHelpers.Write(machineType, (uint)machine);
            return HResult.S_OK;
        }

        int ICLRDataTarget.GetPointerSize(uint* pointerSize)
        {
            NativeInteropHelpers.Write(pointerSize, (uint)_memoryService.PointerSize);
            return HResult.S_OK;
        }

        int ICLRDataTarget.GetImageBase(string imagePath, ulong* baseAddress)
        {
            IModule module = _moduleService.GetModuleFromModuleName(imagePath).FirstOrDefault();
            if (module != null)
            {
                NativeInteropHelpers.Write(baseAddress, module.ImageBase);
                return HResult.S_OK;
            }
            NativeInteropHelpers.Write(baseAddress);
            return HResult.E_FAIL;
        }

        int ICLRDataTarget.ReadVirtual(ulong address, byte* buffer, uint bytesRequested, uint* bytesRead) =>
            ReadVirtual(address, buffer, bytesRequested, bytesRead);

        int ICLRDataTarget.WriteVirtual(ulong address, byte* buffer, uint bytesRequested, uint* bytesWritten)
        {
            address &= _ignoreAddressBitsMask;
            if (!_memoryService.WriteMemory(address, new Span<byte>(buffer, unchecked((int)bytesRequested)), out int written))
            {
                NativeInteropHelpers.Write(bytesWritten);
                return HResult.E_FAIL;
            }
            NativeInteropHelpers.Write(bytesWritten, (uint)written);
            return HResult.S_OK;
        }

        int ICLRDataTarget.GetTLSValue(uint threadID, uint index, ulong* value) => HResult.E_NOTIMPL;

        int ICLRDataTarget.SetTLSValue(uint threadID, uint index, ulong value) => HResult.E_NOTIMPL;

        int ICLRDataTarget.GetCurrentThreadID(uint* threadID)
        {
            uint? id = _contextService.GetCurrentThread()?.ThreadId;
            if (id.HasValue)
            {
                NativeInteropHelpers.Write(threadID, id.Value);
                return HResult.S_OK;
            }
            NativeInteropHelpers.Write(threadID);
            return HResult.E_FAIL;
        }

        int ICLRDataTarget.GetThreadContext(uint threadID, uint contextFlags, uint contextSize, byte* context) =>
            GetThreadContext(threadID, contextFlags, contextSize, context);

        int ICLRDataTarget.SetThreadContext(uint threadID, uint contextSize, byte* context) => HResult.E_NOTIMPL;

        int ICLRDataTarget.Request(uint reqCode, uint inBufferSize, byte* inBuffer, uint outBufferSize, byte* outBuffer) => HResult.E_NOTIMPL;

        #endregion

        #region ICLRDataTarget2

        int ICLRDataTarget2.AllocVirtual(ClrDataAddress addr, uint size, uint typeFlags, uint protectFlags, ClrDataAddress* virt)
        {
            if (_remoteMemoryService == null)
            {
                return HResult.E_NOTIMPL;
            }
            if (!_remoteMemoryService.AllocateMemory(addr, size, typeFlags, protectFlags, out ulong remoteAddress))
            {
                return HResult.E_FAIL;
            }
            if (virt != null)
            {
                *virt = remoteAddress;
            }
            return HResult.S_OK;
        }

        int ICLRDataTarget2.FreeVirtual(ClrDataAddress addr, uint size, uint typeFlags)
        {
            if (_remoteMemoryService == null)
            {
                return HResult.E_NOTIMPL;
            }
            if (!_remoteMemoryService.FreeMemory(addr, size, typeFlags))
            {
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        #endregion

        #region ICLRDataTarget4 / ICorDebugDataTarget4

        int ICLRDataTarget4.VirtualUnwind(uint threadId, uint contextSize, byte* context)
        {
            try
            {
                if (_threadUnwindService == null)
                {
                    return HResult.E_NOTIMPL;
                }
                if (context == null || contextSize > int.MaxValue)
                {
                    return HResult.E_INVALIDARG;
                }
                return _threadUnwindService.Unwind(threadId, new Span<byte>(context, (int)contextSize));
            }
            catch (DiagnosticsException)
            {
                return HResult.E_INVALIDARG;
            }
        }

        #endregion

        #region ICLRMetadataLocator

        int ICLRMetadataLocator.GetMetadata(string imagePath, uint imageTimestamp, uint imageSize, Guid* mvid, uint mdRva, uint flags, uint bufferSize, byte* buffer, uint* dataSize)
        {
            return _symbolService.GetMetadataLocator(imagePath, imageTimestamp, imageSize, (IntPtr)mvid, mdRva, flags, bufferSize, (IntPtr)buffer, (IntPtr)dataSize);
        }

        #endregion

        #region ICLRRuntimeLocator

        int ICLRRuntimeLocator.GetRuntimeBase(ulong* baseAddress)
        {
            NativeInteropHelpers.Write(baseAddress, _runtime.RuntimeModule.ImageBase);
            return HResult.S_OK;
        }

        #endregion

        #region ICLRContractLocator

        int ICLRContractLocator.GetContractDescriptor(ulong* contractAddress)
        {
            NativeInteropHelpers.Write(contractAddress);
            ClrInfo clrInfo = _runtime.Services.GetService<ClrInfo>();
            if (clrInfo is null)
            {
                return HResult.E_FAIL;
            }
            ulong address = clrInfo.ContractDescriptorAddress;
            if (address == 0)
            {
                return HResult.E_FAIL;
            }
            NativeInteropHelpers.Write(contractAddress, address);
            return HResult.S_OK;
        }

        #endregion

        #region ICLRSymbolProvider

        int ICLRSymbolProvider.TryGetSymbolName(ulong address, uint cchName, char* pName, uint* pcchNameActual, ulong* pDisplacement)
        {
            if (cchName > int.MaxValue)
            {
                return HResult.E_INVALIDARG;
            }

            address &= _ignoreAddressBitsMask;

            try
            {
                if (_symbolProvider is null)
                {
                    return HResult.E_NOTIMPL;
                }

                if (!_symbolProvider.TryGetSymbolName(address, out string symbolName, out ulong displacement)
                    || string.IsNullOrEmpty(symbolName))
                {
                    return HResult.E_FAIL;
                }

                if (pcchNameActual != null)
                {
                    *pcchNameActual = (uint)symbolName.Length + 1;
                }
                if (pDisplacement != null)
                {
                    *pDisplacement = displacement;
                }

                if (cchName == 0 || pName == null)
                {
                    return HResult.S_OK;
                }

                int copy = Math.Min(symbolName.Length, (int)cchName - 1);
                for (int i = 0; i < copy; i++)
                {
                    pName[i] = symbolName[i];
                }
                pName[copy] = '\0';
                return copy < symbolName.Length ? HResult.S_FALSE : HResult.S_OK;
            }
            catch
            {
                return HResult.E_FAIL;
            }
        }

        int ICLRSymbolProvider.TryGetSymbolAddress(ulong moduleBase, string name, ulong* pAddress)
        {
            if (pAddress == null)
            {
                return HResult.E_INVALIDARG;
            }
            *pAddress = 0;

            moduleBase &= _ignoreAddressBitsMask;

            try
            {
                if (_symbolProvider is null)
                {
                    return HResult.E_NOTIMPL;
                }

                if (string.IsNullOrEmpty(name))
                {
                    return HResult.E_INVALIDARG;
                }

                // Bare symbol names only -- '!' is reserved as the SOS module
                // separator and is not produced by any of the mangling toolchains
                // we target.
                if (name.IndexOf('!') >= 0)
                {
                    return HResult.E_INVALIDARG;
                }

                if (_symbolProvider.TryGetSymbolAddress(moduleBase, name, out ulong address) && address != 0)
                {
                    *pAddress = address;
                    return HResult.S_OK;
                }
                return HResult.E_FAIL;
            }
            catch
            {
                return HResult.E_FAIL;
            }
        }

        int ICLRSymbolProvider.TryGetFieldOffset(ulong moduleBase, string typeName, string fieldName, uint* pOffset)
        {
            if (pOffset == null)
            {
                return HResult.E_INVALIDARG;
            }
            *pOffset = 0;

            moduleBase &= _ignoreAddressBitsMask;

            try
            {
                if (_symbolProvider is null)
                {
                    return HResult.E_NOTIMPL;
                }

                if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(fieldName))
                {
                    return HResult.E_INVALIDARG;
                }

                if (_symbolProvider.TryGetFieldOffset(moduleBase, typeName, fieldName, out uint offset))
                {
                    *pOffset = offset;
                    return HResult.S_OK;
                }
                return HResult.E_FAIL;
            }
            catch
            {
                return HResult.E_FAIL;
            }
        }

        #endregion

        #region ICorDebugDataTarget / ICorDebugMutableDataTarget

        int ICorDebugDataTarget.GetPlatform(int* pTargetPlatform)
        {
            CorDebugPlatform platform;
            if (_target.OperatingSystem == OSPlatform.Windows)
            {
                switch (_target.Architecture)
                {
                    case Architecture.X64:
                        platform = CorDebugPlatform.CORDB_PLATFORM_WINDOWS_AMD64;
                        break;
                    case Architecture.X86:
                        platform = CorDebugPlatform.CORDB_PLATFORM_WINDOWS_X86;
                        break;
                    case Architecture.Arm:
                        platform = CorDebugPlatform.CORDB_PLATFORM_WINDOWS_ARM;
                        break;
                    case Architecture.Arm64:
                        platform = CorDebugPlatform.CORDB_PLATFORM_WINDOWS_ARM64;
                        break;
                    default:
                        return HResult.E_FAIL;
                }
            }
            else if (_target.OperatingSystem == OSPlatform.Linux || _target.OperatingSystem == OSPlatform.OSX)
            {
                switch (_target.Architecture)
                {
                    case Architecture.X64:
                        platform = CorDebugPlatform.CORDB_PLATFORM_POSIX_AMD64;
                        break;
                    case Architecture.X86:
                        platform = CorDebugPlatform.CORDB_PLATFORM_POSIX_X86;
                        break;
                    case Architecture.Arm:
                        platform = CorDebugPlatform.CORDB_PLATFORM_POSIX_ARM;
                        break;
                    case Architecture.Arm64:
                        platform = CorDebugPlatform.CORDB_PLATFORM_POSIX_ARM64;
                        break;
                    case (Architecture)6 /* Architecture.LoongArch64 */:
                        platform = CorDebugPlatform.CORDB_PLATFORM_POSIX_LOONGARCH64;
                        break;
                    case (Architecture)9 /* Architecture.RiscV64 */:
                        platform = CorDebugPlatform.CORDB_PLATFORM_POSIX_RISCV64;
                        break;
                    default:
                        return HResult.E_FAIL;
                }
            }
            else
            {
                return HResult.E_FAIL;
            }
            if (pTargetPlatform != null)
            {
                *pTargetPlatform = (int)platform;
            }
            return HResult.S_OK;
        }

        int ICorDebugDataTarget.ReadVirtual(ulong address, byte* pBuffer, uint bytesRequested, uint* pBytesRead) =>
            ReadVirtual(address, pBuffer, bytesRequested, pBytesRead);

        int ICorDebugDataTarget.GetThreadContext(uint threadId, uint contextFlags, uint contextSize, byte* pContext) =>
            GetThreadContext(threadId, contextFlags, contextSize, pContext);

        int ICorDebugMutableDataTarget.WriteVirtual(ulong address, byte* pBuffer, uint bytesRequested)
        {
            address &= _ignoreAddressBitsMask;
            if (!_memoryService.WriteMemory(address, new Span<byte>(pBuffer, unchecked((int)bytesRequested)), out _))
            {
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        int ICorDebugMutableDataTarget.SetThreadContext(uint threadId, uint contextSize, byte* pContext) => HResult.E_NOTIMPL;

        int ICorDebugMutableDataTarget.ContinueStatusChanged(uint threadId, uint continueStatus) => HResult.E_NOTIMPL;

        #endregion

        #region ICorDebugMetaDataLocator

        int ICorDebugMetaDataLocator.GetMetaData(string imagePath, uint imageTimestamp, uint imageSize, uint pathBufferSize, uint* pPathBufferSize, char* pPathBuffer)
        {
            return _symbolService.GetICorDebugMetadataLocator(imagePath, imageTimestamp, imageSize, pathBufferSize, (IntPtr)pPathBufferSize, (IntPtr)pPathBuffer);
        }

        #endregion

        private int ReadVirtual(ulong address, byte* buffer, uint bytesRequested, uint* bytesRead)
        {
            Debug.Assert(address != MagicCallbackConstant);
            int read = 0;
            if (bytesRequested > 0)
            {
                address &= _ignoreAddressBitsMask;
                if (!_memoryService.ReadMemory(address, (IntPtr)buffer, unchecked((int)bytesRequested), out read))
                {
                    Trace.TraceError("DataTargetWrapper.ReadVirtual FAILED address {0:X16} size {1:X8}", address, bytesRequested);
                    NativeInteropHelpers.Write(bytesRead);
                    return HResult.E_FAIL;
                }
            }
            NativeInteropHelpers.Write(bytesRead, (uint)read);
            return HResult.S_OK;
        }

        private int GetThreadContext(uint threadID, uint contextFlags, uint contextSize, byte* context)
        {
            try
            {
                _threadService.GetThreadFromId(threadID).GetThreadContext((IntPtr)context, unchecked((int)contextSize));
            }
            catch (Exception ex) when (ex is DiagnosticsException or ArgumentOutOfRangeException)
            {
                Trace.TraceError($"DataTargetWrapper.GetThreadContext({threadID:X8}) FAILED");
                return HResult.E_INVALIDARG;
            }
            return HResult.S_OK;
        }
    }
}
