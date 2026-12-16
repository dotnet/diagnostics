// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Host services implementation for the LLDB plugin (<c>libsosplugin</c>).
/// </summary>
[GeneratedComClass]
public sealed partial class LldbHostServices : HostServices, ILldbHostServices
{
    private LldbHostServices(string? extensionPath, ImmutableArray<IDiagnosticsModule> additionalModules)
        : base(HostType.Lldb, extensionPath, additionalModules)
    {
    }

    /// <summary>
    /// Initializes SOS for the LLDB plugin host.
    /// </summary>
    /// <param name="lldbServices">The native <see cref="INativeLldbServices"/> COM interface implemented by <c>libsosplugin</c>.</param>
    /// <param name="extensionPath">Path and filename of the native plugin library.</param>
    /// <param name="additionalModules">Optional additional modules to register after the built-in modules.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    public static int Initialize(
        INativeLldbServices? lldbServices,
        string? extensionPath = null,
        IEnumerable<IDiagnosticsModule>? additionalModules = null)
    {
        ImmutableArray<IDiagnosticsModule> modules = ValidateAdditionalModules(additionalModules);
        if (lldbServices is null)
        {
            return HResult.E_INVALIDARG;
        }
        if (Instance is not null)
        {
            return HResult.S_OK;
        }

        LldbHostServices hostServices = new(extensionPath, modules);
        int hr = hostServices.RegisterDebuggerServices(lldbServices);
        if (hr < 0)
        {
            hostServices.Uninitialize();
            return hr;
        }
        Instance = hostServices;
        return HResult.S_OK;
    }

    int ILldbHostServices.UpdateTarget(uint processId) => UpdateTarget(processId);

    void ILldbHostServices.FlushTarget() => FlushTarget();

    void ILldbHostServices.DestroyTarget() => DestroyTarget();

    int ILldbHostServices.DispatchCommand(string? commandName, string? commandArguments)
        => DispatchCommand(commandName, commandArguments);

    void ILldbHostServices.Uninitialize() => Uninitialize();

    private int RegisterDebuggerServices(INativeLldbServices lldbServices)
    {
        Trace.TraceInformation("LldbHostServices.RegisterDebuggerServices");
        if (DebuggerServices is not null)
        {
            return HResult.E_FAIL;
        }

        LldbDebuggerServices services = new(lldbServices);
        DebuggerServices = services;

        int hr = InitializeGlobalServices(services, serviceContainer => {
            serviceContainer.AddService(lldbServices);
            serviceContainer.AddService<INativeDebuggerExpressionService>(services);
            serviceContainer.AddService<IThreadStackTraceService>(services);
        });
        if (hr < 0)
        {
            return hr;
        }

        RefreshSymbolPath();
        if (services.GetCurrentProcessId(out uint processId).IsOK)
        {
            hr = UpdateTarget(processId);
            if (hr < 0)
            {
                return hr;
            }
        }
        else
        {
            DestroyTarget();
        }
        return HResult.S_OK;
    }
}
