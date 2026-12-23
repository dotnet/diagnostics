// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma.CrashInfo;
using Microsoft.Diagnostics.Clrma.Dac;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static System.HResults;

namespace Microsoft.Diagnostics.Clrma;

/// <summary>
/// Composite <see cref="ICLRManagedAnalysis"/> provider that tries <see cref="CrashInfoClrmaProvider"/>
/// (NativeAOT / embedded crash info) first and falls back to <see cref="DacClrmaProvider"/> (CoreCLR / .NET Framework).
/// </summary>
[GeneratedComClass]
public sealed partial class ClrmaManagedAnalysis : ICLRManagedAnalysis
{
    private readonly IHost _host;
    private ICLRManagedAnalysis? _activeProvider;

    public ClrmaManagedAnalysis(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        _host = host;
    }

    int ICLRManagedAnalysis.GetProviderName(out string? bstrProvider)
    {
        bstrProvider = "SOSCLRMA";
        return S_OK;
    }

    int ICLRManagedAnalysis.AssociateClient(nint pUnknown)
    {
        _activeProvider = null;
        _host.Services.GetService<ISOSModule>()?.FlushCheck();

        ITarget? target = _host.Services.GetService<IContextService>()?.GetCurrentTarget()
            ?? _host.EnumerateTargets().FirstOrDefault();
        if (target is null)
        {
            return E_NOINTERFACE;
        }

        IServiceProvider services = target.Services;
        ClrmaConfiguration configuration = _host.Services.GetService<ClrmaConfiguration>() ?? new ClrmaConfiguration();

        if (configuration.CrashInfoClrmaEnabled)
        {
            CrashInfoClrmaProvider crashInfoProvider = new(target, services)
            {
                ModuleEnumerationScheme = configuration.ModuleEnumerationScheme,
            };
            int hr = crashInfoProvider.AssociateClient(pUnknown);
            if (hr >= 0)
            {
                Trace.TraceInformation("ClrmaManagedAnalysis: selected CrashInfoClrmaProvider");
                _activeProvider = crashInfoProvider;
                return S_OK;
            }
            Trace.TraceInformation($"ClrmaManagedAnalysis: CrashInfoClrmaProvider.AssociateClient returned 0x{hr:x8}; falling back");
        }

        if (configuration.DacClrmaEnabled)
        {
            // Dac based CLRMA does not support NativeAOT. Fallback to other providers if available.
            IRuntime? runtime = services.GetService<IContextService>()?.GetCurrentRuntime()
                ?? services.GetService<IRuntimeService>()?.EnumerateRuntimes().FirstOrDefault();

            if (runtime?.RuntimeType == RuntimeType.NativeAOT)
            {
                Trace.TraceInformation("ClrmaManagedAnalysis: NativeAOT runtime without crash info; no provider");
                return E_NOINTERFACE;
            }

            DacClrmaProvider dacProvider = new(target, services);
            int hr = dacProvider.AssociateClient(pUnknown);
            if (hr >= 0)
            {
                Trace.TraceInformation("ClrmaManagedAnalysis: selected DacClrmaProvider");
                _activeProvider = dacProvider;
                return S_OK;
            }
            Trace.TraceError($"ClrmaManagedAnalysis: DacClrmaProvider.AssociateClient failed 0x{hr:x8}");
        }

        return E_NOINTERFACE;
    }

    int ICLRManagedAnalysis.GetThread(uint osThreadId, out ICLRMAClrThread? ppClrThread)
    {
        ppClrThread = null;
        return _activeProvider is not null ? _activeProvider.GetThread(osThreadId, out ppClrThread) : E_FAIL;
    }

    int ICLRManagedAnalysis.GetException(ulong addr, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        return _activeProvider is not null ? _activeProvider.GetException(addr, out ppClrException) : E_FAIL;
    }

    int ICLRManagedAnalysis.GetObjectInspection(out ICLRMAObjectInspection? ppObjectInspection)
    {
        ppObjectInspection = null;
        return _activeProvider is not null ? _activeProvider.GetObjectInspection(out ppObjectInspection) : E_FAIL;
    }
}
