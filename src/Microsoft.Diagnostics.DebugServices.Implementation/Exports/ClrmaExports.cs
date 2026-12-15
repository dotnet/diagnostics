// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Implementation;

<<<<<<<< da1f4cf5899caccf8345871e238de225cb65846f:src/Microsoft.Diagnostics.DebugServices.Implementation/Exports/ClrmaExports.cs
namespace SOS.NativeAot;
========
namespace Microsoft.Diagnostics.Clrma;
>>>>>>>> c5c528681fb078f78dd91ea02574375e5afc539f:src/Microsoft.Diagnostics.Clrma/ClrmaExports.cs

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
            IHost? host = HostServices.Instance;
            if (host is null)
            {
                return HResult.E_FAIL;
            }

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

