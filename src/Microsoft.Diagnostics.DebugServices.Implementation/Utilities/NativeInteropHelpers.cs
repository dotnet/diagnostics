// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    /// <summary>
    /// Helper methods for native library exports and COM wrappers.
    /// </summary>
    public static class NativeInteropHelpers
    {
        /// <summary>
        /// Helper to get a delegate for an exported function from a native library.
        /// </summary>
        /// <typeparam name="T">function delegate</typeparam>
        /// <param name="library">module handle</param>
        /// <param name="functionName">name of function</param>
        /// <returns>delegate instance or null</returns>
        public static T GetDelegateFunction<T>(IntPtr library, string functionName)
            where T : Delegate
        {
            IntPtr functionAddress = Microsoft.Diagnostics.Runtime.DataTarget.PlatformFunctions.GetLibraryExport(library, functionName);
            if (functionAddress == IntPtr.Zero)
            {
                return default;
            }
            return Marshal.GetDelegateForFunctionPointer<T>(functionAddress);
        }

        internal static unsafe void Write(uint* pointer, uint value = 0)
        {
            if (pointer != null)
            {
                *pointer = value;
            }
        }

        internal static unsafe void Write(ulong* pointer, ulong value = 0)
        {
            if (pointer != null)
            {
                *pointer = value;
            }
        }
    }

    public static class ComWrapper
    {
        /// <summary>
        /// Releases a COM proxy created with <see cref="UniqueComInterfaceMarshaller{T}"/>.
        /// The owner must call this only once and must not use the proxy afterward.
        /// </summary>
        public static void FinalReleaseUniqueProxy(ComObject proxy)
        {
            proxy.FinalRelease();
            // .NET 8 does not suppress the proxy finalizer after releasing its COM references.
            GC.SuppressFinalize(proxy);
        }

        /// <summary>
        /// Asserts that the reference count doesn't go below 0.
        /// </summary>
        /// <param name="comCallable">wrapper instance</param>
        public static void ReleaseWithCheck(this COMCallableIUnknown comCallable)
        {
            int count = comCallable.Release();
            Debug.Assert(count >= 0);
        }

        /// <summary>
        /// Asserts that the reference count doesn't go below 0.
        /// </summary>
        /// <param name="callableCOM">wrapper instance</param>
        public static void ReleaseWithCheck(this CallableCOMWrapper callableCOM)
        {
            int count = callableCOM.Release();
            Debug.Assert(count >= 0);
        }

        /// <summary>
        /// Asserts that the reference count doesn't go below 0.
        /// </summary>
        /// <param name="punk">COM interface pointer</param>
        public static void ReleaseWithCheck(IntPtr punk)
        {
            int count = COMHelper.Release(punk);
            Debug.Assert(count >= 0);
        }
    }
}
