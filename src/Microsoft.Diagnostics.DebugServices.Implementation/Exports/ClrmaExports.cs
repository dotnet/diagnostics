// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace SOS.NativeAot;

internal static class ClrmaExports
{
    [UnmanagedCallersOnly(EntryPoint = "CLRMACreateInstance", CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int CreateInstance(void** ppClrma)
    {
        if (ppClrma is null)
        {
            return HResult.E_INVALIDARG;
        }

        *ppClrma = null;
        try
        {
            HostServices? host = HostServices.Instance;
            if (host is null)
            {
                return HResult.E_FAIL;
            }

            // !analyze calls this directly rather than through an SOS command, so create the target here.
            host.FlushCheck();

            ClrmaManagedAnalysis instance = new(host);
            *ppClrma = ComInterfaceMarshaller<ICLRManagedAnalysis>.ConvertToUnmanaged(instance);
            return *ppClrma is not null ? HResult.S_OK : HResult.E_FAIL;
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return Marshal.GetHRForException(ex);
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "CLRMAReleaseInstance", CallConvs = [typeof(CallConvStdcall)])]
    private static int ReleaseInstance() => HResult.S_OK;
}
