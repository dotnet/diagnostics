// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Pure managed host services implementation directly wrapping WinDbg/CDB's <see cref="INativeDebugClient"/>.
/// </summary>
public sealed class DbgEngHostServices : HostServices
{
    private DbgEngDebuggerServices? _dbgEngServices;

    private DbgEngHostServices(string? extensionPath, ImmutableArray<IDiagnosticsModule> additionalModules)
        : base(HostType.DbgEng, extensionPath, additionalModules)
    {
    }

    /// <summary>
    /// Initializes SOS directly against a WinDbg/CDB <see cref="INativeDebugClient"/> without any native C++ bridge.
    /// </summary>
    /// <param name="debugClient">The host <see cref="INativeDebugClient"/> COM interface.</param>
    /// <param name="extensionPath">Optional full path to <c>sos.dll</c> for resolving sibling assets.</param>
    /// <param name="additionalModules">Optional additional modules to register after the built-in modules.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    public static int Initialize(
        INativeDebugClient debugClient,
        string? extensionPath = null,
        IEnumerable<IDiagnosticsModule>? additionalModules = null)
    {
        if (debugClient is null)
        {
            return HResult.E_INVALIDARG;
        }
        ImmutableArray<IDiagnosticsModule> modules = ValidateAdditionalModules(additionalModules);

        if (Instance is not null)
        {
            return HResult.S_OK;
        }

        DbgEngHostServices hostServices = new(extensionPath, modules);
        int hr = hostServices.RegisterDbgEngClient(debugClient);
        if (hr < 0)
        {
            hostServices.Uninitialize();
            return hr;
        }
        Instance = hostServices;
        return HResult.S_OK;
    }

    private int RegisterDbgEngClient(INativeDebugClient debugClient)
    {
        Trace.TraceInformation("DbgEngHostServices.RegisterDbgEngClient");
        if (DebuggerServices is not null)
        {
            return HResult.E_FAIL;
        }

        DbgEngDebuggerServices dbgEngServices;
        try
        {
            dbgEngServices = DbgEngDebuggerServices.Create(this, debugClient);
        }
        catch (InvalidCastException ex)
        {
            Trace.TraceError(ex.Message);
            return HResult.E_NOINTERFACE;
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return HResult.E_FAIL;
        }

        _dbgEngServices = dbgEngServices;
        DebuggerServices = dbgEngServices;

        int hr = InitializeGlobalServices(dbgEngServices, serviceContainer => {
            // DbgEng interfaces from the host INativeDebugClient.
            // The live event service borrows this client and owns the child client it creates.
            serviceContainer.AddService(debugClient);
            if (debugClient is INativeDebugControl control)
            {
                serviceContainer.AddService(control);
            }
            if (debugClient is INativeDebugSymbols symbols)
            {
                serviceContainer.AddService(symbols);
            }
            if (debugClient is INativeDebugSymbols3 symbols3)
            {
                serviceContainer.AddService(symbols3);
            }
            if (debugClient is INativeDebugSystemObjects systemObjects)
            {
                serviceContainer.AddService(systemObjects);
            }

            serviceContainer.AddService<INativeDebuggerExpressionService>(dbgEngServices);
            serviceContainer.AddService<INativeDebuggerDumpService>(dbgEngServices);
            serviceContainer.AddService<IRemoteMemoryService>(dbgEngServices);
            serviceContainer.AddService<IThreadStackTraceService>(dbgEngServices);
        });
        if (hr < 0)
        {
            return hr;
        }

        // Fixes "Unable to read dynamic function table entries" errors by disabling the WinDbg security
        // feature that prevents loading out-of-proc stack walkers.
        dbgEngServices.ExecuteSilent(".settings set EngineInitialization.VerifyFunctionTableCallbacks=false");

        if (((INativeDebuggerDumpService)dbgEngServices).IsMinidump() == HResult.S_OK)
        {
            dbgEngServices.OutputString(
                DEBUG_OUTPUT.NORMAL,
                "----------------------------------------------------------------------------\n" +
                "The user dump currently examined is a minidump. Consequently, only a subset\n" +
                "of sos.dll functionality will be available. If needed, attaching to the live\n" +
                "process or debugging a full dump will allow access to sos.dll's full feature\n" +
                "set.\n" +
                "To create a full user dump use the command: .dump /ma <filename>\n" +
                "----------------------------------------------------------------------------\n");
        }

        RefreshSymbolPath();
        if (dbgEngServices.GetCurrentProcessId(out uint processId).IsOK)
        {
            hr = UpdateTarget(processId);
            if (hr < 0)
            {
                return hr;
            }
        }
        return HResult.S_OK;
    }

    public override int DispatchCommand(string? commandName, string? commandArguments)
    {
        if (_dbgEngServices is not null)
        {
            _dbgEngServices.FlushCheck();
            if (_dbgEngServices.GetCurrentProcessId(out uint processId).IsOK)
            {
                UpdateTarget(processId);
            }
        }
        return base.DispatchCommand(commandName, commandArguments);
    }

    protected override void OnUninitialize()
    {
        _dbgEngServices = null;
    }
}
