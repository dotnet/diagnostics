// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using static System.HResults;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.Clrma.Dac;

internal readonly record struct ClrmaStackFrame(ulong IP, ulong SP, string Module, string Function, ulong Displacement);

/// <summary>
/// <see cref="ICLRManagedAnalysis"/> provider backed directly by <see cref="ISOSDacInterface"/> and <see cref="IXCLRDataProcess"/>
/// (CoreCLR and .NET Framework targets).
/// </summary>
internal sealed class DacClrmaProvider : ICLRManagedAnalysis
{
    private const uint DebugAnyId = uint.MaxValue;
    private const uint LastEventThreadId = uint.MaxValue;
    private const int MaxStringLength = 0x200000;
    private const int E_UNEXPECTED = unchecked((int)0x8000FFFF);

    private readonly ITarget _target;
    private readonly IServiceProvider _services;
    private ISOSDacInterface? _sosDac;
    private IXCLRDataProcess? _clrData;
    private IMemoryService? _memory;
    private IModuleService? _modules;
    private IThreadService? _threads;
    private INativeDebugControl? _debugControl;
    private INativeDebugSystemObjects? _debugSystem;
    private INativeDebugSymbols? _debugSymbols;
    private INativeDebugSymbols3? _debugSymbols3;
    private DacpUsefulGlobalsData _usefulGlobals;
    private IDisposable? _flushRegistration;
    private bool _associated;

    public DacClrmaProvider(ITarget target, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(services);

        _target = target;
        _services = services;
    }

    internal ISOSDacInterface SosDac => _sosDac ?? throw new InvalidOperationException("DacClrmaProvider is not associated.");

    internal IXCLRDataProcess ClrData => _clrData ?? throw new InvalidOperationException("DacClrmaProvider is not associated.");

    internal IMemoryService Memory => _memory ?? throw new InvalidOperationException("DacClrmaProvider is not associated.");

    internal IThreadService? Threads => _threads;

    internal Architecture Architecture => _target.Architecture;

    internal int PointerSize => Memory.PointerSize;

    internal ClrDataAddress ExceptionMethodTable => _usefulGlobals.ExceptionMethodTable;

    internal ClrDataAddress ObjectMethodTable => _usefulGlobals.ObjectMethodTable;

    public int GetProviderName(out string? bstrProvider)
    {
        bstrProvider = "SOSCLRMA";
        return S_OK;
    }

    public unsafe int AssociateClient(nint pUnknown)
    {
        Reset();

        IRuntime? runtime = _services.GetService<IContextService>()?.GetCurrentRuntime()
            ?? _services.GetService<IRuntimeService>()?.EnumerateRuntimes().FirstOrDefault();
        if (runtime is null)
        {
            Trace.TraceError("DacClrmaProvider.AssociateClient: no managed runtime found");
            return E_NOINTERFACE;
        }

        RuntimeWrapper? runtimeWrapper = runtime.Services.GetService<RuntimeWrapper>();
        if (runtimeWrapper is null)
        {
            Trace.TraceError("DacClrmaProvider.AssociateClient: RuntimeWrapper unavailable");
            return E_NOINTERFACE;
        }

        if (runtimeWrapper.GetSosDac(out ISOSDacInterface? sosDac) != 0 || sosDac is null || sosDac is not IXCLRDataProcess clrData)
        {
            Trace.TraceError("DacClrmaProvider.AssociateClient: failed to acquire ISOSDacInterface/IXCLRDataProcess");
            return E_NOINTERFACE;
        }

        IMemoryService? memory = _services.GetService<IMemoryService>();
        if (memory is null)
        {
            return E_NOINTERFACE;
        }

        _sosDac = sosDac;
        _clrData = clrData;
        _memory = memory;
        _modules = _services.GetService<IModuleService>();
        _threads = _services.GetService<IThreadService>();
        _debugControl = _services.GetService<INativeDebugControl>();
        _debugSystem = _services.GetService<INativeDebugSystemObjects>();
        _debugSymbols = _services.GetService<INativeDebugSymbols>();
        _debugSymbols3 = _services.GetService<INativeDebugSymbols3>();
        _clrData.Flush();

        // Ignore failure retrieving useful globals (same as native ClrmaManagedAnalysis::AssociateClient).
        DacpUsefulGlobalsData globals = default;
        if (_sosDac.GetUsefulGlobals(&globals) == 0)
        {
            _usefulGlobals = globals;
        }

        _associated = true;
        WeakReference<DacClrmaProvider> weakSelf = new(this);
        _flushRegistration = _target.OnFlushEvent.RegisterOneShot(() =>
        {
            if (weakSelf.TryGetTarget(out DacClrmaProvider? self))
            {
                self.Reset();
            }
        });
        return S_OK;
    }

    public int GetThread(uint osThreadId, out ICLRMAClrThread? ppClrThread)
    {
        ppClrThread = null;
        if (!_associated)
        {
            return E_FAIL;
        }

        if (osThreadId == 0)
        {
            IContextService? context = _services.GetService<IContextService>();
            IThread? current = context?.GetCurrentThread();
            if (current is null)
            {
                return E_INVALIDARG;
            }
            osThreadId = current.ThreadId;
        }
        else if (osThreadId == LastEventThreadId)
        {
            if (_debugControl is null || _debugSystem is null)
            {
                return E_NOTIMPL;
            }

            int eventHr = _debugControl.GetLastEventThreadIndex(out uint threadIndex);
            if (eventHr < 0)
            {
                return eventHr;
            }
            if (threadIndex == DebugAnyId)
            {
                return E_INVALIDARG;
            }

            int threadHr = _debugSystem.GetThreadSystemIdByIndex(threadIndex, out uint sysId);
            if (threadHr < 0)
            {
                return threadHr;
            }
            osThreadId = sysId;
        }

        if (osThreadId == 0 || osThreadId == LastEventThreadId)
        {
            return E_UNEXPECTED;
        }

        DacClrmaThread thread = new(this, osThreadId);
        int hr = thread.Initialize();
        if (hr < 0)
        {
            return hr;
        }

        ppClrThread = thread;
        return S_OK;
    }

    public int GetException(ulong addr, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        if (!_associated)
        {
            return E_FAIL;
        }

        if (addr == 0)
        {
            int hr = GetThread(0, out ICLRMAClrThread? thread);
            if (hr < 0 || thread is null)
            {
                return hr < 0 ? hr : E_FAIL;
            }
            return thread.GetCurrentException(out ppClrException);
        }

        ppClrException = new DacClrmaException(this, ToClrDataAddress(addr, PointerSize));
        return S_OK;
    }

    public int GetObjectInspection(out ICLRMAObjectInspection? ppObjectInspection)
    {
        ppObjectInspection = null;
        return E_NOTIMPL;
    }

    internal unsafe bool ReadPointer(ClrDataAddress address, out ClrDataAddress value)
    {
        value = 0;
        ulong targetAddr = ToTargetAddress(address, PointerSize);
        if (Memory.ReadPointer(targetAddr, out ulong ptr))
        {
            value = ToClrDataAddress(ptr, PointerSize);
            return true;
        }
        return false;
    }

    internal unsafe bool IsExceptionObject(ClrDataAddress methodTable)
    {
        if (ExceptionMethodTable == 0)
        {
            return true;
        }

        ClrDataAddress walkMt = methodTable;
        DacpMethodTableData mtData = default;
        for (int depth = 0; walkMt != 0 && depth < 64; depth++)
        {
            if (walkMt == ExceptionMethodTable)
            {
                return true;
            }
            if (SosDac.GetMethodTableData(walkMt, &mtData) != 0)
            {
                break;
            }
            walkMt = mtData.parentMethodTable;
        }
        return false;
    }

    internal unsafe string? GetMethodTableName(ClrDataAddress methodTable) =>
        ReadComString((count, buffer, needed) => SosDac.GetMethodTableName(methodTable, count, buffer, needed));

    internal unsafe string? GetStringObject(ClrDataAddress stringObject)
    {
        if (stringObject == 0)
        {
            return null;
        }

        DacpObjectData objData = default;
        if (SosDac.GetObjectData(stringObject, &objData) != 0 || objData.Size > MaxStringLength)
        {
            return null;
        }

        return ReadComString((count, buffer, needed) =>
        {
            int hr = SosDac.GetObjectStringData(stringObject, count, buffer, needed);
            if (*needed > MaxStringLength)
            {
                *needed = 0;
                return E_FAIL;
            }
            return hr;
        });
    }

    internal unsafe ClrmaStackFrame GetMethodDescInfo(ClrDataAddress methodDesc, ulong ip, ulong sp, bool stripFunctionParameters)
    {
        ulong displacement = 0;
        string moduleName = string.Empty;
        string functionName = string.Empty;

        DacpMethodDescData mdData = default;
        if (SosDac.GetMethodDescData(methodDesc, 0, &mdData, 0, null, null) == 0)
        {
            if (ip > 0)
            {
                ulong nativeCodeAddr = ToTargetAddress(mdData.NativeCodeAddr, PointerSize);
                if (ip >= nativeCodeAddr)
                {
                    displacement = ip - nativeCodeAddr;
                }
            }

            DacpModuleData moduleData = default;
            if (SosDac.GetModuleData(mdData.ModulePtr, &moduleData) == 0)
            {
                moduleName = ResolveModuleName(moduleData, ip);
            }

            string? mdName = ReadComString((count, buffer, needed) => SosDac.GetMethodDescName(methodDesc, count, buffer, needed));
            if (!string.IsNullOrEmpty(mdName))
            {
                functionName = mdName;
                int bangIdx = functionName.IndexOf('!');
                if (bangIdx >= 0)
                {
                    if (string.IsNullOrEmpty(moduleName))
                    {
                        moduleName = functionName[..bangIdx];
                    }
                    functionName = functionName[(bangIdx + 1)..];
                }
                if (stripFunctionParameters)
                {
                    int parenIdx = functionName.IndexOf('(');
                    if (parenIdx >= 0)
                    {
                        functionName = functionName[..parenIdx];
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(moduleName))
        {
            moduleName = "UNKNOWN";
        }
        if (string.IsNullOrEmpty(functionName))
        {
            functionName = "UNKNOWN";
        }

        return new ClrmaStackFrame(ip, sp, moduleName, functionName, displacement);
    }

    private unsafe string ResolveModuleName(DacpModuleData moduleData, ulong ip)
    {
        ClrDataAddress peBase = 0;
        ulong baseAddress = 0;
        uint index = DebugAnyId;
        if (SosDac.GetPEFileBase(moduleData.PEAssembly, &peBase) == 0 && peBase != 0)
        {
            baseAddress = ToTargetAddress(peBase, PointerSize);
        }
        else if (ip != 0 && _debugSymbols is not null)
        {
            if (_debugSymbols.GetModuleByOffset(ip, 0, out index, out baseAddress) < 0)
            {
                baseAddress = 0;
                index = DebugAnyId;
            }
        }

        if (baseAddress != 0 || index != DebugAnyId)
        {
            if (_debugSymbols3 is not null &&
                _debugSymbols3.TryGetModuleNameWide(DEBUG_MODNAME.MODULE, index, baseAddress, out string? wideName))
            {
                return wideName;
            }

            if (_debugSymbols is not null &&
                _debugSymbols.TryGetModuleName(index, baseAddress, out string? ansiName))
            {
                return ansiName;
            }

            if (_debugSymbols is null && _modules is not null && baseAddress != 0)
            {
                try
                {
                    IModule? mod = _modules.GetModuleFromBaseAddress(baseAddress);
                    if (mod is not null && !string.IsNullOrEmpty(mod.FileName))
                    {
                        return FormatShortModuleName(mod.FileName);
                    }
                }
                catch (DiagnosticsException)
                {
                }
            }
        }

        if (_debugSymbols is null && ip != 0 && _modules is not null)
        {
            try
            {
                IModule? mod = _modules.GetModuleFromAddress(ip);
                if (mod is not null && !string.IsNullOrEmpty(mod.FileName))
                {
                    return FormatShortModuleName(mod.FileName);
                }
            }
            catch (DiagnosticsException)
            {
            }
        }

        string? peFileName = ReadComString((count, buffer, needed) => SosDac.GetPEFileName(moduleData.PEAssembly, count, buffer, needed));
        if (!string.IsNullOrEmpty(peFileName))
        {
            return ExtractFileName(peFileName);
        }

        DacComNullableByRef<IXCLRDataModule> moduleRef = new(isNullRef: false);
        if (SosDac.GetModule(moduleData.Address, moduleRef) == 0 && moduleRef.Interface is IXCLRDataModule clrModule)
        {
            string? fileName = ReadComString((count, buffer, needed) => clrModule.GetFileName(count, needed, buffer));
            if (!string.IsNullOrEmpty(fileName))
            {
                return ExtractFileName(fileName);
            }
        }

        return string.Empty;
    }

    private string FormatShortModuleName(string filePath)
    {
        string name = ExtractFileName(filePath);
        int dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            name = name[..dot];
        }
        return name.Replace('.', '_');
    }

    private string ExtractFileName(string fullPath)
    {
        char sep = _target.OperatingSystem == OSPlatform.Windows ? '\\' : '/';
        int idx = fullPath.LastIndexOf(sep);
        return idx >= 0 ? fullPath[(idx + 1)..] : fullPath;
    }

    private void Reset()
    {
        _flushRegistration?.Dispose();
        _flushRegistration = null;
        _sosDac = null;
        _clrData = null;
        _memory = null;
        _modules = null;
        _threads = null;
        _debugControl = null;
        _debugSystem = null;
        _debugSymbols = null;
        _debugSymbols3 = null;
        _usefulGlobals = default;
        _associated = false;
    }
}
