// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.FileFormats.ELF;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    public sealed unsafe class RuntimeWrapper : IDisposable
    {
        #region DAC and DBI function delegates

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int DllMainDelegate(
            IntPtr instance,
            int reason,
            IntPtr reserved);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int CLRDataCreateInstanceDelegate(
            in Guid riid,
            IntPtr dacDataInterface,
            out IntPtr ppObj);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int OpenVirtualProcessImpl2Delegate(
            ulong clrInstanceId,
            IntPtr dataTarget,
            [MarshalAs(UnmanagedType.LPWStr)] string dacModulePath,
            ref ClrDebuggingVersion maxDebuggerSupportedVersion,
            ref Guid riid,
            out IntPtr instance,
            out ClrDebuggingProcessFlags flags);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int OpenVirtualProcessImplDelegate(
            ulong clrInstanceId,
            IntPtr dataTarget,
            IntPtr dacHandle,
            ref ClrDebuggingVersion maxDebuggerSupportedVersion,
            ref Guid riid,
            out IntPtr instance,
            out ClrDebuggingProcessFlags flags);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int OpenVirtualProcessDelegate(
            ulong clrInstanceId,
            IntPtr dataTarget,
            IntPtr dacHandle,
            ref Guid riid,
            out IntPtr instance,
            out ClrDebuggingProcessFlags flags);

        #endregion

        private readonly IServiceProvider _services;
        private readonly IRuntime _runtime;
        private IntPtr _clrDataProcess = IntPtr.Zero;
        private IntPtr _managedDacProcess;
        private IXCLRDataProcess _managedDac;
        private IntPtr _corDebugProcess = IntPtr.Zero;
        private IntPtr _managedCorDebugProcess;
        private ICorDebugProcess _managedCorDebug;
        private IntPtr _dacHandle = IntPtr.Zero;
        private IntPtr _dbiHandle = IntPtr.Zero;
        private string _dacLoadPath;
        private readonly List<VerifiedLibraryCopy> _libraryCopies = [];

        public RuntimeWrapper(IServiceProvider services, IRuntime runtime)
        {
            Debug.Assert(services != null);
            Debug.Assert(runtime != null);
            _services = services;
            _runtime = runtime;
        }

        public void Dispose()
        {
            Trace.TraceInformation("RuntimeWrapper.Dispose");
            ReleaseManagedCorDebug();
            ReleaseManagedDac();
            if (_corDebugProcess != IntPtr.Zero)
            {
                ComWrapper.ReleaseWithCheck(_corDebugProcess);
                _corDebugProcess = IntPtr.Zero;
            }
            if (_clrDataProcess != IntPtr.Zero)
            {
                ComWrapper.ReleaseWithCheck(_clrDataProcess);
                _clrDataProcess = IntPtr.Zero;
            }
            if (_dacHandle != IntPtr.Zero)
            {
                // Previously, the DAC was freed here, but as we transition to the cDAC which uses NativeAOT,
                // it is no longer possible to free the DAC library when it is using the shimmed cDAC.
                _dacHandle = IntPtr.Zero;
            }
            if (_dbiHandle != IntPtr.Zero)
            {
                DataTarget.PlatformFunctions.FreeLibrary(_dbiHandle);
                _dbiHandle = IntPtr.Zero;
            }
            // Best effort: copies of libraries that are still loaded (the DAC is never freed) can't be deleted.
            foreach (VerifiedLibraryCopy libraryCopy in _libraryCopies)
            {
                libraryCopy.Dispose();
            }
            _libraryCopies.Clear();
        }

        private int GetClrDataProcess(
            CDacLoadPolicy policy,
            out IntPtr clrDataProcess)
        {
            clrDataProcess = IntPtr.Zero;
            bool cdacOnly = policy == CDacLoadPolicy.OnlyUseCDac;

            int cdacActivationResult = HResult.E_NOINTERFACE;
            if (policy != CDacLoadPolicy.UseLegacyDac)
            {
                try
                {
                    Trace.TraceInformation($"Runtime #{_runtime.Id} native data-access: requesting an IXCLRDataProcess (cDAC preferred)");
                    cdacActivationResult = _runtime.GetClrDataProcessFromCDac(out IntPtr cdacDataProcess);
                    clrDataProcess = cdacDataProcess;
                    if (cdacActivationResult >= 0 && cdacDataProcess != IntPtr.Zero)
                    {
                        Trace.TraceInformation($"Runtime #{_runtime.Id} native data-access: received an IXCLRDataProcess");
                    }
                    else
                    {
                        Trace.TraceInformation(cdacOnly
                            ? $"Runtime #{_runtime.Id} native data-access: no IXCLRDataProcess was created under forced cDAC policy"
                            : $"Runtime #{_runtime.Id} native data-access: no IXCLRDataProcess was created; falling back to the in-box DAC");
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceError(ex.ToString());
                    cdacActivationResult = ex.HResult;
                }
            }
            if (clrDataProcess == IntPtr.Zero && cdacOnly)
            {
                Trace.TraceError($"Runtime #{_runtime.Id} native data-access: cDAC was forced but could not service this runtime; not falling back to the DAC");
                return cdacActivationResult;
            }
            if (clrDataProcess == IntPtr.Zero)
            {
                if (_clrDataProcess == IntPtr.Zero)
                {
                    try
                    {
                        Trace.TraceInformation($"Runtime #{_runtime.Id} native data-access: creating IXCLRDataProcess from the in-box DAC");
                        _clrDataProcess = CreateClrDataProcessFromDac(GetDacHandle());
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceError(ex.ToString());
                    }
                }
                clrDataProcess = _clrDataProcess;
            }
            if (clrDataProcess == IntPtr.Zero)
            {
                return HResult.E_NOINTERFACE;
            }
            return HResult.S_OK;
        }

        private CDacLoadPolicy GetCDacLoadPolicy()
        {
            return _services.GetService<ISettingsService>()?.CDacLoadPolicy ?? CDacLoadPolicy.PreferCDac;
        }

        /// <summary>
        /// Gets the selected SOS DAC interface. The wrapper owns the proxy and can release it on a DAC switch or disposal.
        /// </summary>
        public int GetSosDac(out ISOSDacInterface dac)
        {
            int hr = GetClrDataProcess(out IXCLRDataProcess dataProcess);
            dac = dataProcess as ISOSDacInterface;
            return dac != null ? HResult.S_OK : hr < 0 ? hr : HResult.E_NOINTERFACE;
        }

        /// <summary>
        /// Gets the selected DAC process. The wrapper owns the proxy and can release it on a DAC switch or disposal.
        /// </summary>
        internal int GetClrDataProcess(out IXCLRDataProcess dataProcess)
        {
            dataProcess = null;
            int hr = GetClrDataProcess(GetCDacLoadPolicy(), out IntPtr process);
            if (hr < 0 || process == IntPtr.Zero)
            {
                return hr < 0 ? hr : HResult.E_NOINTERFACE;
            }

            if (process != _managedDacProcess)
            {
                // Target flushes recreate the runtime scope and its DAC; wrapping a DAC does not invalidate its cache.
                ReleaseManagedDac();
                _managedDac = UniqueComInterfaceMarshaller<IXCLRDataProcess>.ConvertToManaged((void*)process);
                _managedDacProcess = process;
            }

            dataProcess = _managedDac;
            return dataProcess != null ? HResult.S_OK : HResult.E_NOINTERFACE;
        }

        private void ReleaseManagedDac()
        {
            if ((object)_managedDac is ComObject proxy)
            {
                ComWrapper.FinalReleaseUniqueProxy(proxy);
            }
            _managedDac = null;
            _managedDacProcess = IntPtr.Zero;
        }

        /// <summary>
        /// Gets the ICorDebugProcess interface for this runtime. The wrapper owns the proxy and releases it on disposal.
        /// </summary>
        public int GetCorDebugProcess(out ICorDebugProcess corDebugProcess)
        {
            corDebugProcess = null;
            int hr = GetCorDebugInterface(out IntPtr process);
            if (hr < 0 || process == IntPtr.Zero)
            {
                return hr < 0 ? hr : HResult.E_NOINTERFACE;
            }

            if (process != _managedCorDebugProcess)
            {
                ReleaseManagedCorDebug();
                _managedCorDebug = UniqueComInterfaceMarshaller<ICorDebugProcess>.ConvertToManaged((void*)process);
                _managedCorDebugProcess = process;
            }

            corDebugProcess = _managedCorDebug;
            return corDebugProcess != null ? HResult.S_OK : HResult.E_NOINTERFACE;
        }

        private void ReleaseManagedCorDebug()
        {
            if ((object)_managedCorDebug is ComObject proxy)
            {
                ComWrapper.FinalReleaseUniqueProxy(proxy);
            }
            _managedCorDebug = null;
            _managedCorDebugProcess = IntPtr.Zero;
        }

        private int GetCorDebugInterface(out IntPtr corDebugProcess)
        {
            int result = HResult.S_OK;
            if (_corDebugProcess == IntPtr.Zero)
            {
                try
                {
                    result = CreateCorDebugProcess(out _corDebugProcess);
                }
                catch (Exception ex)
                {
                    Trace.TraceError(ex.ToString());
                    result = ex.HResult;
                }
            }
            corDebugProcess = _corDebugProcess;
            if (corDebugProcess == IntPtr.Zero)
            {
                return result < 0 ? result : HResult.E_NOINTERFACE;
            }
            return HResult.S_OK;
        }

        private IntPtr CreateClrDataProcessFromDac(IntPtr dacHandle)
        {
            if (dacHandle == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            CLRDataCreateInstanceDelegate createInstance = NativeInteropHelpers.GetDelegateFunction<CLRDataCreateInstanceDelegate>(dacHandle, "CLRDataCreateInstance");
            if (createInstance == null)
            {
                Trace.TraceError("Failed to obtain DAC CLRDataCreateInstance");
                return IntPtr.Zero;
            }
            DataTargetWrapper dataTarget = new(_services, _runtime);
            void* nativeDataTarget = ComInterfaceMarshaller<ICLRDataTarget>.ConvertToUnmanaged(dataTarget);
            try
            {
                Guid iid = typeof(IXCLRDataProcess).GUID;
                int hr = createInstance(in iid, (IntPtr)nativeDataTarget, out IntPtr unk);
                if (hr != 0)
                {
                    Trace.TraceError($"CLRDataCreateInstance FAILED {hr:X8}");
                    return IntPtr.Zero;
                }
                return unk;
            }
            finally
            {
                ComInterfaceMarshaller<ICLRDataTarget>.Free(nativeDataTarget);
            }
        }

        private int CreateCorDebugProcess(out IntPtr corDebugProcess)
        {
            corDebugProcess = IntPtr.Zero;
            CDacLoadPolicy policy =
                _services.GetService<ISettingsService>()?.CDacLoadPolicy ?? CDacLoadPolicy.PreferCDac;
            if (_runtime.RuntimeType == RuntimeType.Desktop)
            {
                return policy == CDacLoadPolicy.OnlyUseCDac
                    ? HResult.E_NOINTERFACE
                    : CreateDesktopCorDebugProcess(out corDebugProcess);
            }

            using RuntimeLibraryProvider libraryProvider = new(
                _runtime.GetDbiFilePath,
                () => _runtime.GetDacFilePath(out _),
                _services.GetService<ISettingsService>()?.DacSignatureVerificationEnabled ?? true,
                _libraryCopies);

            IClrDataProcessActivator activator = _services.GetService<IClrDataProcessActivator>();
            if (activator is null)
            {
                return HResult.E_NOINTERFACE;
            }

            return activator.CreateCorDebugProcess(
                _runtime,
                libraryProvider.ILibraryProvider,
                policy,
                out corDebugProcess);
        }

        private int CreateDesktopCorDebugProcess(out IntPtr corDebugProcess)
        {
            corDebugProcess = IntPtr.Zero;
            string dacFilePath = _runtime.GetDacFilePath(out bool verifySignature);
            string dbiFilePath = _runtime.GetDbiFilePath();
            if (string.IsNullOrEmpty(dacFilePath) || string.IsNullOrEmpty(dbiFilePath))
            {
                Trace.TraceError($"Could not find matching Desktop DAC or DBI for this runtime: {_runtime.RuntimeModule.FileName}");
                return HResult.E_NOINTERFACE;
            }

            IntPtr dacHandle = GetDacHandle();
            if (dacHandle == IntPtr.Zero)
            {
                return HResult.E_NOINTERFACE;
            }
            if (_dbiHandle == IntPtr.Zero)
            {
                _dbiHandle = LoadLibraryWithSignatureVerification(dbiFilePath, verifySignature, out VerifiedLibraryCopy dbiCopy);
                if (_dbiHandle == IntPtr.Zero)
                {
                    return HResult.E_NOINTERFACE;
                }
                if (dbiCopy is not null)
                {
                    _libraryCopies.Add(dbiCopy);
                }
            }

            ClrDebuggingVersion maxDebuggerSupportedVersion = new()
            {
                StructVersion = 0,
                Major = 4,
                Minor = 0,
                Build = 0,
                Revision = 0,
            };
            DataTargetWrapper dataTarget = new(_services, _runtime);
            void* nativeDataTarget = ComInterfaceMarshaller<ICorDebugDataTarget>.ConvertToUnmanaged(dataTarget);
            ulong clrInstanceId = _runtime.RuntimeModule.ImageBase;
            Guid iid = typeof(ICorDebugProcess).GUID;
            try
            {
                OpenVirtualProcessImpl2Delegate openVirtualProcessImpl2 =
                    NativeInteropHelpers.GetDelegateFunction<OpenVirtualProcessImpl2Delegate>(_dbiHandle, "OpenVirtualProcessImpl2");
                if (openVirtualProcessImpl2 is not null)
                {
                    int hr = openVirtualProcessImpl2(
                        clrInstanceId,
                        (IntPtr)nativeDataTarget,
                        _dacLoadPath,
                        ref maxDebuggerSupportedVersion,
                        ref iid,
                        out IntPtr process,
                        out _);
                    return CompleteDesktopCorDebugActivation(hr, process, out corDebugProcess);
                }

                OpenVirtualProcessImplDelegate openVirtualProcessImpl =
                    NativeInteropHelpers.GetDelegateFunction<OpenVirtualProcessImplDelegate>(_dbiHandle, "OpenVirtualProcessImpl");
                if (openVirtualProcessImpl is not null)
                {
                    int hr = openVirtualProcessImpl(
                        clrInstanceId,
                        (IntPtr)nativeDataTarget,
                        dacHandle,
                        ref maxDebuggerSupportedVersion,
                        ref iid,
                        out IntPtr process,
                        out _);
                    return CompleteDesktopCorDebugActivation(hr, process, out corDebugProcess);
                }

                OpenVirtualProcessDelegate openVirtualProcess =
                    NativeInteropHelpers.GetDelegateFunction<OpenVirtualProcessDelegate>(_dbiHandle, "OpenVirtualProcess");
                if (openVirtualProcess is not null)
                {
                    int hr = openVirtualProcess(
                        clrInstanceId,
                        (IntPtr)nativeDataTarget,
                        dacHandle,
                        ref iid,
                        out IntPtr process,
                        out _);
                    return CompleteDesktopCorDebugActivation(hr, process, out corDebugProcess);
                }
                Trace.TraceError("Desktop DBI OpenVirtualProcess export not found");
                return HResult.E_NOINTERFACE;
            }
            finally
            {
                ComInterfaceMarshaller<ICorDebugDataTarget>.Free(nativeDataTarget);
            }
        }

        private static int CompleteDesktopCorDebugActivation(
            int hr,
            IntPtr process,
            out IntPtr corDebugProcess)
        {
            corDebugProcess = IntPtr.Zero;
            if (hr < 0 || process == IntPtr.Zero)
            {
                if (process != IntPtr.Zero)
                {
                    ComWrapper.ReleaseWithCheck(process);
                }
                return hr < 0 ? hr : HResult.E_NOINTERFACE;
            }
            corDebugProcess = process;
            return HResult.S_OK;
        }

        private IntPtr GetDacHandle()
        {
            if (_dacHandle == IntPtr.Zero)
            {
                string dacFilePath = _runtime.GetDacFilePath(out bool verifySignature);
                if (dacFilePath == null)
                {
                    Trace.TraceError($"Could not find matching DAC for this runtime: {_runtime.RuntimeModule.FileName}");
                    return IntPtr.Zero;
                }
                _dacHandle = LoadDacLibrary(dacFilePath, verifySignature, out VerifiedLibraryCopy dacCopy);
                if (dacCopy is not null)
                {
                    _libraryCopies.Add(dacCopy);
                }
                _dacLoadPath = dacCopy?.FilePath ?? dacFilePath;
            }
            return _dacHandle;
        }

        private static IntPtr LoadDacLibrary(string dacFilePath, bool verifySignature, out VerifiedLibraryCopy dacCopy)
        {
            IntPtr dacHandle = LoadLibraryWithSignatureVerification(dacFilePath, verifySignature, out dacCopy);
            if (dacHandle == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                DllMainDelegate dllmain = NativeInteropHelpers.GetDelegateFunction<DllMainDelegate>(dacHandle, "DllMain");
                dllmain?.Invoke(dacHandle, 1, IntPtr.Zero);
            }
            return dacHandle;
        }

        internal static IntPtr LoadLibraryWithSignatureVerification(string libraryPath, bool verifySignature, out VerifiedLibraryCopy libraryCopy)
        {
            libraryCopy = null;
            IntPtr libraryHandle = IntPtr.Zero;
            IDisposable fileLock = null;
            VerifiedLibraryCopy verifiedCopy = null;
            string loadPath = libraryPath;
            try
            {
                if (verifySignature)
                {
                    // Verify and load a private copy so the original can't be swapped between the two.
                    try
                    {
                        verifiedCopy = VerifiedLibraryCopy.Create(libraryPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceError($"Copying {libraryPath} for verification FAILED {ex.Message}");
                        return IntPtr.Zero;
                    }
                    loadPath = verifiedCopy.FilePath;
                    Trace.TraceInformation($"Verifying library signing and cert {libraryPath} (copied to {loadPath})");

                    if (!AuthenticodeUtil.VerifyDacDll(loadPath, out fileLock))
                    {
                        return IntPtr.Zero;
                    }
                }
                try
                {
                    libraryHandle = DataTarget.PlatformFunctions.LoadLibrary(loadPath);
                }
                catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
                {
                    Trace.TraceError($"LoadLibrary({loadPath}) FAILED {ex}");
                    return IntPtr.Zero;
                }
            }
            finally
            {
                // Keep the verified file locked until it is loaded.
                fileLock?.Dispose();
                if (libraryHandle == IntPtr.Zero)
                {
                    verifiedCopy?.Dispose();
                }
            }
            Debug.Assert(libraryHandle != IntPtr.Zero);
            libraryCopy = verifiedCopy;
            return libraryHandle;
        }
    }
}
