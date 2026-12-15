// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace SOS.NativeAot
{
    internal static partial class SosModules
    {
        internal static partial IEnumerable<IDiagnosticsModule> GetAdditionalModules();
    }

    /// <summary>
    /// NativeAOT export for the LLDB plugin (<c>libsosplugin</c>) on Unix.
    /// </summary>
    internal static unsafe class LldbExports
    {
        [UnmanagedCallersOnly(EntryPoint = "SOSInitialize", CallConvs = [typeof(CallConvCdecl)])]
        private static int Initialize(byte* sosNativePath, void* debuggerServices, void** hostServices)
        {
            if (hostServices is not null)
            {
                *hostServices = null;
            }
            if (sosNativePath is null || debuggerServices is null || hostServices is null)
            {
                return HResult.E_INVALIDARG;
            }

            try
            {
                string? path = Marshal.PtrToStringUTF8((IntPtr)sosNativePath);
                if (path is null)
                {
                    return HResult.E_INVALIDARG;
                }

                INativeLldbServices? native = UniqueComInterfaceMarshaller<INativeLldbServices>.ConvertToManaged(debuggerServices);
                if (native is null)
                {
                    return HResult.E_NOINTERFACE;
                }

                int hr = LldbHostServices.Initialize(native, path, SosModules.GetAdditionalModules());
                if (hr < 0)
                {
                    return hr;
                }

                if (HostServices.Instance is not ILldbHostServices lldbHost)
                {
                    return HResult.E_NOINTERFACE;
                }

                *hostServices = ComInterfaceMarshaller<ILldbHostServices>.ConvertToUnmanaged(lldbHost);
                return HResult.S_OK;
            }
            catch (InvalidCastException ex)
            {
                Trace.TraceError(ex.ToString());
                return HResult.E_NOINTERFACE;
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return Marshal.GetHRForException(ex);
            }
        }
    }
}
