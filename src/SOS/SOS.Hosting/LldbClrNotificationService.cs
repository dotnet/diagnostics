// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using SOS.Hosting.Interop;

namespace SOS.Hosting;

internal sealed class LldbClrNotificationService(
    INativeLldbServices lldb,
    INativeLldbServices2? lldb2,
    IContextService context) : ClrNotificationServiceBase(context)
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NativeCallback(IntPtr services);

    private NativeCallback? _nativeCallback;
    private NativeCallback? _runtimeLoadedCallback;
    private bool _installed;

    protected override void Start()
    {
        if (GetCurrentClrDataProcess() is not ISOSDacInterface4)
        {
            throw new DiagnosticsException("The DAC does not support CLR notification arguments required by LLDB.");
        }

        // The LLDB plugin has one exception breakpoint; replace any native SOS callback.
        int hr = lldb.ClearExceptionCallback();
        if (hr < 0)
        {
            throw new DiagnosticsException($"Unable to clear the native LLDB exception callback: {hr:X8}");
        }
        _nativeCallback = HandleException;
        _installed = true;
        hr = lldb.SetExceptionCallback(Marshal.GetFunctionPointerForDelegate(_nativeCallback));
        if (hr < 0)
        {
            throw new DiagnosticsException($"Unable to install the LLDB exception callback: {hr:X8}");
        }
    }

    protected override void Stop() => ClearNativeCallback();

    protected override void StartWaitingForRuntime()
    {
        if (lldb2 is null)
        {
            throw new DiagnosticsException("A loaded managed runtime is required for CLR notifications.");
        }

        if (_runtimeLoadedCallback is null)
        {
            _runtimeLoadedCallback = HandleLldbRuntimeLoaded;
            int hr = lldb2.SetRuntimeLoadedCallback(Marshal.GetFunctionPointerForDelegate(_runtimeLoadedCallback));
            if (hr < 0)
            {
                _runtimeLoadedCallback = null;
                throw new DiagnosticsException($"Unable to install the LLDB runtime-loaded callback: {hr:X8}");
            }
        }
    }

    private int HandleLldbRuntimeLoaded(IntPtr services)
    {
        try
        {
            bool shouldStop = HandleRuntimeLoaded();
            // LLDB's RuntimeLoadedBreakpointCallback continues on S_OK and stops on anything else.
            return shouldStop ? HResult.S_FALSE : HResult.S_OK;
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return HResult.E_FAIL;
        }
        finally
        {
            // RuntimeLoadedBreakpointCallback deletes the native breakpoint after this returns.
            _runtimeLoadedCallback = null;
        }
    }

    private void ClearNativeCallback()
    {
        if (_installed)
        {
            int hr = lldb.ClearExceptionCallback();
            if (hr < 0)
            {
                throw new DiagnosticsException($"Unable to clear the LLDB exception callback: {hr:X8}");
            }
            _installed = false;
            GC.KeepAlive(_nativeCallback);
            _nativeCallback = null;
        }
    }

    private unsafe int HandleException(IntPtr services)
    {
        try
        {
            if (!HasHandlers)
            {
                return HResult.S_FALSE;
            }
            IXCLRDataProcess process = GetCurrentClrDataProcess();
            int flushHr = process.Flush();
            if (flushHr < 0)
            {
                throw new DiagnosticsException($"Unable to flush the CLR data process: {flushHr:X8}");
            }
            if (process is not ISOSDacInterface4 dac)
            {
                throw new DiagnosticsException("The DAC no longer supports CLR notification arguments.");
            }
            ClrDataAddress[] arguments = new ClrDataAddress[3];
            int needed = 0;
            int hr = dac.GetClrNotification(arguments, arguments.Length, &needed);
            if (hr == HResult.E_FAIL)
            {
                return HResult.S_FALSE;
            }
            if (hr < 0 || needed > arguments.Length)
            {
                throw new DiagnosticsException($"Unable to read CLR notification arguments: {hr:X8}, needed {needed}");
            }
            bool shouldStop = DispatchNotification(process, CreateNotificationRecord(arguments));
            return shouldStop ? HResult.S_OK : HResult.S_FALSE;
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return HResult.E_FAIL;
        }
    }
}
