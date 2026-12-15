// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using static System.HResults;

namespace Microsoft.Diagnostics.Clrma.CrashInfo;

/// <summary>
/// <see cref="ICLRManagedAnalysis"/> provider backed by <see cref="ICrashInfoService"/> (NativeAOT and embedded crash-info dumps).
/// </summary>
internal sealed class CrashInfoClrmaProvider : ICLRManagedAnalysis
{
    private const uint DebugAnyId = uint.MaxValue;
    private const uint LastEventThreadId = uint.MaxValue;

    private readonly ITarget _target;
    private readonly IServiceProvider _services;
    private ICrashInfoService? _crashInfoService;

    public CrashInfoClrmaProvider(ITarget target, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(services);

        _target = target;
        _services = services;
    }

    public ModuleEnumerationScheme ModuleEnumerationScheme { get; set; } = ModuleEnumerationScheme.EntryPointAndEntryPointDllModule;

    public int GetProviderName(out string? bstrProvider)
    {
        bstrProvider = "SOSCLRMA";
        return S_OK;
    }

    public int AssociateClient(nint pUnknown)
    {
        // If no crash info service exists, tell Watson/CLRMA to move on to the next provider.
        if (CrashInfoService is null)
        {
            Trace.TraceInformation("CrashInfoClrmaProvider.AssociateClient: no ICrashInfoService available");
            return E_NOINTERFACE;
        }
        return S_OK;
    }

    public int GetThread(uint osThreadId, out ICLRMAClrThread? ppClrThread)
    {
        ppClrThread = null;
        ICrashInfoService? crashInfo = CrashInfoService;
        if (crashInfo is null)
        {
            return E_FAIL;
        }

        IThreadService? threadService = _services.GetService<IThreadService>();
        if (threadService is null)
        {
            return E_FAIL;
        }

        IThread? thread = null;
        try
        {
            if (osThreadId == 0)
            {
                IContextService? context = _services.GetService<IContextService>();
                thread = context?.GetCurrentThread();
            }
            else if (osThreadId == LastEventThreadId)
            {
                INativeDebugControl? debugControl = _services.GetService<INativeDebugControl>();
                INativeDebugSystemObjects? debugSystem = _services.GetService<INativeDebugSystemObjects>();
                if (debugControl is not null && debugSystem is not null)
                {
                    int eventHr = debugControl.GetLastEventThreadIndex(out uint threadIndex);
                    if (eventHr < 0)
                    {
                        return eventHr;
                    }
                    if (threadIndex == DebugAnyId)
                    {
                        return E_INVALIDARG;
                    }

                    int threadHr = debugSystem.GetThreadSystemIdByIndex(threadIndex, out uint sysId);
                    if (threadHr < 0)
                    {
                        return threadHr;
                    }
                    thread = threadService.GetThreadFromId(sysId);
                }
                else
                {
                    thread = crashInfo.ThreadId != 0
                        ? threadService.GetThreadFromId(crashInfo.ThreadId)
                        : _services.GetService<IContextService>()?.GetCurrentThread();
                }
            }
            else
            {
                thread = threadService.GetThreadFromId(osThreadId);
            }
        }
        catch (DiagnosticsException)
        {
        }

        if (thread is null)
        {
            return E_INVALIDARG;
        }

        ppClrThread = new CrashInfoClrmaThread(crashInfo, thread);
        return S_OK;
    }

    public int GetException(ulong addr, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        IException? exception = null;
        try
        {
            exception = CrashInfoService?.GetException(addr);
        }
        catch (ArgumentOutOfRangeException)
        {
        }
        if (exception is null)
        {
            return E_INVALIDARG;
        }
        ppClrException = new CrashInfoClrmaException(exception);
        return S_OK;
    }

    public int GetObjectInspection(out ICLRMAObjectInspection? ppObjectInspection)
    {
        ppObjectInspection = null;
        return E_NOTIMPL;
    }

    private ICrashInfoService? CrashInfoService
    {
        get
        {
            if (_crashInfoService is null)
            {
                _crashInfoService = _services.GetService<ICrashInfoService>()
                    ?? _services.GetService<ICrashInfoModuleService>()?.Create(ModuleEnumerationScheme);
                if (_crashInfoService is not null)
                {
                    WeakReference<CrashInfoClrmaProvider> weakSelf = new(this);
                    _target.OnFlushEvent.RegisterOneShot(() =>
                    {
                        if (weakSelf.TryGetTarget(out CrashInfoClrmaProvider? self))
                        {
                            self._crashInfoService = null;
                        }
                    });
                }
            }
            return _crashInfoService;
        }
    }
}
