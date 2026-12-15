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
using SOS.Hosting;
using SOS.Hosting.DbgEng.Interop;

#pragma warning disable IDE0060 // DbgEng extension exports have fixed native ABI signatures

namespace SOS.Extensions.NativeAot;

internal static partial class SosModules
{
    internal static partial IEnumerable<IDiagnosticsModule> GetAdditionalModules();
}

internal static unsafe partial class DbgEngExports
{
    private const uint GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS = 0x00000004;
    private const uint GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT = 0x00000002;

    private static bool s_initialized;
    private static INativeDebugClient? s_debugClient;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr GetModuleHandleW(string lpModuleName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetModuleHandleExW(uint dwFlags, IntPtr lpModuleName, out IntPtr phModule);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetModuleFileNameW(IntPtr hModule, char* lpFilename, uint nSize);

    [UnmanagedCallersOnly(EntryPoint = "DebugExtensionInitialize", CallConvs = [typeof(CallConvStdcall)])]
    private static int DebugExtensionInitialize(uint* version, uint* flags)
    {
        if (version is null || flags is null)
        {
            return HResult.E_INVALIDARG;
        }

        // DEBUG_EXTENSION_VERSION(2, 0)
        *version = (2u << 16) | 0u;
        *flags = 0;

        if (s_initialized)
        {
            return HResult.S_OK;
        }

        IntPtr debugClientPtr = IntPtr.Zero;
        INativeDebugClient? debugClient = null;
        try
        {
            IntPtr dbgEngModule = GetModuleHandleW("dbgeng.dll");
            if (dbgEngModule == IntPtr.Zero)
            {
                dbgEngModule = NativeLibrary.Load("dbgeng.dll");
            }

            if (!NativeLibrary.TryGetExport(dbgEngModule, "DebugCreate", out IntPtr debugCreateAddr))
            {
                return HResult.E_FAIL;
            }

            delegate* unmanaged[Stdcall]<Guid*, IntPtr*, int> debugCreate =
                (delegate* unmanaged[Stdcall]<Guid*, IntPtr*, int>)debugCreateAddr;

            Guid iid = typeof(INativeDebugClient).GUID;
            int hr = debugCreate(&iid, &debugClientPtr);
            if (hr < 0 || debugClientPtr == IntPtr.Zero)
            {
                return hr < 0 ? hr : (int)HResult.E_FAIL;
            }

            debugClient = UniqueComInterfaceMarshaller<INativeDebugClient>.ConvertToManaged((void*)debugClientPtr);
            if (debugClient is null)
            {
                return HResult.E_NOINTERFACE;
            }

            string? extensionPath = TryGetCurrentModulePath();
            hr = DbgEngHostServices.Initialize(debugClient, extensionPath, SosModules.GetAdditionalModules());
            if (hr < 0)
            {
                return hr;
            }

            s_debugClient = debugClient;
            debugClient = null;
            s_initialized = true;
            return HResult.S_OK;
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return Marshal.GetHRForException(ex);
        }
        finally
        {
            if ((object?)debugClient is ComObject comObject)
            {
                ComWrapper.FinalReleaseUniqueProxy(comObject);
            }
            if (debugClientPtr != IntPtr.Zero)
            {
                Marshal.Release(debugClientPtr);
            }
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "DebugExtensionNotify", CallConvs = [typeof(CallConvStdcall)])]
    private static void DebugExtensionNotify(uint notify, ulong argument)
    {
    }

    [UnmanagedCallersOnly(EntryPoint = "DebugExtensionUninitialize", CallConvs = [typeof(CallConvStdcall)])]
    private static void DebugExtensionUninitialize()
    {
        try
        {
            HostServices.Instance?.Uninitialize();
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
        }
        finally
        {
            if ((object?)s_debugClient is ComObject comObject)
            {
                ComWrapper.FinalReleaseUniqueProxy(comObject);
            }
            s_debugClient = null;
            s_initialized = false;
        }
    }

    private static string? TryGetCurrentModulePath()
    {
        delegate* unmanaged[Stdcall]<uint*, uint*, int> fn = &DebugExtensionInitialize;
        if (!GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            (IntPtr)fn,
            out IntPtr hModule))
        {
            return null;
        }

        const int BufferLength = 1024;
        char* buffer = stackalloc char[BufferLength];
        uint len = GetModuleFileNameW(hModule, buffer, BufferLength);
        return len > 0 && len < BufferLength ? new string(buffer, 0, (int)len) : null;
    }

    internal static int Dispatch(string commandName, byte* args)
    {
        try
        {
            HostServices? host = HostServices.Instance;
            if (host is null)
            {
                return HResult.E_FAIL;
            }

            string commandArgs = args is not null ? (Marshal.PtrToStringAnsi((IntPtr)args) ?? string.Empty) : string.Empty;
            return host.DispatchCommand(commandName, commandArgs);
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return Marshal.GetHRForException(ex);
        }
    }

    private static int DispatchExt(byte* args)
    {
        try
        {
            HostServices? host = HostServices.Instance;
            if (host is null)
            {
                return HResult.E_FAIL;
            }

            string raw = args is not null ? (Marshal.PtrToStringAnsi((IntPtr)args) ?? string.Empty) : string.Empty;
            ReadOnlySpan<char> trimmed = raw.AsSpan().TrimStart();
            if (trimmed.IsEmpty)
            {
                return host.DispatchCommand("soshelp", string.Empty);
            }

            int splitIndex = 0;
            while (splitIndex < trimmed.Length && !char.IsWhiteSpace(trimmed[splitIndex]))
            {
                splitIndex++;
            }

            string commandName = trimmed.Slice(0, splitIndex).ToString();
            string commandArgs = splitIndex < trimmed.Length ? trimmed.Slice(splitIndex).TrimStart().ToString() : string.Empty;
            return host.DispatchCommand(commandName, commandArgs);
        }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            return Marshal.GetHRForException(ex);
        }
    }

    // Bridge commands
    [UnmanagedCallersOnly(EntryPoint = "ext", CallConvs = [typeof(CallConvStdcall)])]
    private static int Ext(IntPtr client, byte* args) => DispatchExt(args);
    [UnmanagedCallersOnly(EntryPoint = "sos", CallConvs = [typeof(CallConvStdcall)])]
    private static int Sos(IntPtr client, byte* args) => DispatchExt(args);

    // Exported SOS commands and WinDbg case/short aliases matching sos.def
    [UnmanagedCallersOnly(EntryPoint = "AnalyzeOOM", CallConvs = [typeof(CallConvStdcall)])]
    private static int AnalyzeOOM(IntPtr client, byte* args) => Dispatch("analyzeoom", args);
    [UnmanagedCallersOnly(EntryPoint = "analyzeoom", CallConvs = [typeof(CallConvStdcall)])]
    private static int Analyzeoom(IntPtr client, byte* args) => Dispatch("analyzeoom", args);
    [UnmanagedCallersOnly(EntryPoint = "ao", CallConvs = [typeof(CallConvStdcall)])]
    private static int Ao(IntPtr client, byte* args) => Dispatch("analyzeoom", args);

    [UnmanagedCallersOnly(EntryPoint = "assemblies", CallConvs = [typeof(CallConvStdcall)])]
    private static int Assemblies(IntPtr client, byte* args) => Dispatch("clrmodules", args);
    [UnmanagedCallersOnly(EntryPoint = "clrmodules", CallConvs = [typeof(CallConvStdcall)])]
    private static int Clrmodules(IntPtr client, byte* args) => Dispatch("clrmodules", args);

    [UnmanagedCallersOnly(EntryPoint = "bpmd", CallConvs = [typeof(CallConvStdcall)])]
    private static int Bpmd(IntPtr client, byte* args) => Dispatch("bpmd", args);
    [UnmanagedCallersOnly(EntryPoint = "BPMD", CallConvs = [typeof(CallConvStdcall)])]
    private static int BpmdUpper(IntPtr client, byte* args) => Dispatch("bpmd", args);

    [UnmanagedCallersOnly(EntryPoint = "ClrStack", CallConvs = [typeof(CallConvStdcall)])]
    private static int ClrStack(IntPtr client, byte* args) => Dispatch("clrstack", args);
    [UnmanagedCallersOnly(EntryPoint = "clrstack", CallConvs = [typeof(CallConvStdcall)])]
    private static int Clrstack(IntPtr client, byte* args) => Dispatch("clrstack", args);
    [UnmanagedCallersOnly(EntryPoint = "CLRStack", CallConvs = [typeof(CallConvStdcall)])]
    private static int CLRStack(IntPtr client, byte* args) => Dispatch("clrstack", args);

    [UnmanagedCallersOnly(EntryPoint = "clrma", CallConvs = [typeof(CallConvStdcall)])]
    private static int Clrma(IntPtr client, byte* args) => Dispatch("clrma", args);
    [UnmanagedCallersOnly(EntryPoint = "clrmaconfig", CallConvs = [typeof(CallConvStdcall)])]
    private static int Clrmaconfig(IntPtr client, byte* args) => Dispatch("clrmaconfig", args);

    [UnmanagedCallersOnly(EntryPoint = "COMState", CallConvs = [typeof(CallConvStdcall)])]
    private static int COMState(IntPtr client, byte* args) => Dispatch("comstate", args);
    [UnmanagedCallersOnly(EntryPoint = "comstate", CallConvs = [typeof(CallConvStdcall)])]
    private static int Comstate(IntPtr client, byte* args) => Dispatch("comstate", args);

    [UnmanagedCallersOnly(EntryPoint = "crashinfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int Crashinfo(IntPtr client, byte* args) => Dispatch("crashinfo", args);

    [UnmanagedCallersOnly(EntryPoint = "dbgout", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dbgout(IntPtr client, byte* args) => Dispatch("dbgout", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpALC", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpALC(IntPtr client, byte* args) => Dispatch("dumpalc", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpalc", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpalc(IntPtr client, byte* args) => Dispatch("dumpalc", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpArray", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpArray(IntPtr client, byte* args) => Dispatch("dumparray", args);
    [UnmanagedCallersOnly(EntryPoint = "da", CallConvs = [typeof(CallConvStdcall)])]
    private static int Da(IntPtr client, byte* args) => Dispatch("dumparray", args);
    [UnmanagedCallersOnly(EntryPoint = "dumparray", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumparray(IntPtr client, byte* args) => Dispatch("dumparray", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpAssembly", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpAssembly(IntPtr client, byte* args) => Dispatch("dumpassembly", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpassembly", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpassembly(IntPtr client, byte* args) => Dispatch("dumpassembly", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpAsync", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpAsync(IntPtr client, byte* args) => Dispatch("dumpasync", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpasync", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpasync(IntPtr client, byte* args) => Dispatch("dumpasync", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpCCW", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpCCW(IntPtr client, byte* args) => Dispatch("dumpccw", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpccw", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpccw(IntPtr client, byte* args) => Dispatch("dumpccw", args);
    [UnmanagedCallersOnly(EntryPoint = "Dumpccw", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpccwMixed(IntPtr client, byte* args) => Dispatch("dumpccw", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpClass", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpClass(IntPtr client, byte* args) => Dispatch("dumpclass", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpclass", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpclass(IntPtr client, byte* args) => Dispatch("dumpclass", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpDelegate", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpDelegate(IntPtr client, byte* args) => Dispatch("dumpdelegate", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpdelegate", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpdelegate(IntPtr client, byte* args) => Dispatch("dumpdelegate", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpDomain", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpDomain(IntPtr client, byte* args) => Dispatch("dumpdomain", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpdomain", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpdomain(IntPtr client, byte* args) => Dispatch("dumpdomain", args);

    [UnmanagedCallersOnly(EntryPoint = "dumpexceptions", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpexceptions(IntPtr client, byte* args) => Dispatch("dumpexceptions", args);
    [UnmanagedCallersOnly(EntryPoint = "DumpExceptions", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpExceptions(IntPtr client, byte* args) => Dispatch("dumpexceptions", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpGCData", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpGCData(IntPtr client, byte* args) => Dispatch("dumpgcdata", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpgcdata", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpgcdata(IntPtr client, byte* args) => Dispatch("dumpgcdata", args);
    [UnmanagedCallersOnly(EntryPoint = "dgc", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dgc(IntPtr client, byte* args) => Dispatch("dumpgcdata", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpGCConfigLog", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpGCConfigLog(IntPtr client, byte* args) => Dispatch("dumpgcconfiglog", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpgcconfiglog", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpgcconfiglog(IntPtr client, byte* args) => Dispatch("dumpgcconfiglog", args);
    [UnmanagedCallersOnly(EntryPoint = "dclog", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dclog(IntPtr client, byte* args) => Dispatch("dumpgcconfiglog", args);

    [UnmanagedCallersOnly(EntryPoint = "dumpgen", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpgen(IntPtr client, byte* args) => Dispatch("dumpgen", args);
    [UnmanagedCallersOnly(EntryPoint = "dg", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dg(IntPtr client, byte* args) => Dispatch("dumpgen", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpHeap", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpHeap(IntPtr client, byte* args) => Dispatch("dumpheap", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpheap", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpheap(IntPtr client, byte* args) => Dispatch("dumpheap", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpHttp", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpHttp(IntPtr client, byte* args) => Dispatch("dumphttp", args);
    [UnmanagedCallersOnly(EntryPoint = "dumphttp", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumphttp(IntPtr client, byte* args) => Dispatch("dumphttp", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpIL", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpIL(IntPtr client, byte* args) => Dispatch("dumpil", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpil", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpil(IntPtr client, byte* args) => Dispatch("dumpil", args);

    [UnmanagedCallersOnly(EntryPoint = "dumplocks", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumplocks(IntPtr client, byte* args) => Dispatch("dumplocks", args);
    [UnmanagedCallersOnly(EntryPoint = "DumpLocks", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpLocks(IntPtr client, byte* args) => Dispatch("dumplocks", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpLog", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpLog(IntPtr client, byte* args) => Dispatch("dumplog", args);
    [UnmanagedCallersOnly(EntryPoint = "dumplog", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumplog(IntPtr client, byte* args) => Dispatch("dumplog", args);
    [UnmanagedCallersOnly(EntryPoint = "Dumplog", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumplogMixed(IntPtr client, byte* args) => Dispatch("dumplog", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpMD", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpMD(IntPtr client, byte* args) => Dispatch("dumpmd", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpmd", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpmd(IntPtr client, byte* args) => Dispatch("dumpmd", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpModule", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpModule(IntPtr client, byte* args) => Dispatch("dumpmodule", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpmodule", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpmodule(IntPtr client, byte* args) => Dispatch("dumpmodule", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpMT", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpMT(IntPtr client, byte* args) => Dispatch("dumpmt", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpmt", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpmt(IntPtr client, byte* args) => Dispatch("dumpmt", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpObj", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpObj(IntPtr client, byte* args) => Dispatch("dumpobj", args);
    [UnmanagedCallersOnly(EntryPoint = "do", CallConvs = [typeof(CallConvStdcall)])]
    private static int Do(IntPtr client, byte* args) => Dispatch("dumpobj", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpobj", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpobj(IntPtr client, byte* args) => Dispatch("dumpobj", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpRCW", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpRCW(IntPtr client, byte* args) => Dispatch("dumprcw", args);
    [UnmanagedCallersOnly(EntryPoint = "dumprcw", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumprcw(IntPtr client, byte* args) => Dispatch("dumprcw", args);
    [UnmanagedCallersOnly(EntryPoint = "Dumprcw", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumprcwMixed(IntPtr client, byte* args) => Dispatch("dumprcw", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpRequests", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpRequests(IntPtr client, byte* args) => Dispatch("dumprequests", args);
    [UnmanagedCallersOnly(EntryPoint = "dumprequests", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumprequests(IntPtr client, byte* args) => Dispatch("dumprequests", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpRuntimeTypes", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpRuntimeTypes(IntPtr client, byte* args) => Dispatch("dumpruntimetypes", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpruntimetypes", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpruntimetypes(IntPtr client, byte* args) => Dispatch("dumpruntimetypes", args);
    [UnmanagedCallersOnly(EntryPoint = "Dumpruntimetypes", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpruntimetypesMixed(IntPtr client, byte* args) => Dispatch("dumpruntimetypes", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpSig", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpSig(IntPtr client, byte* args) => Dispatch("dumpsig", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpsig", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpsig(IntPtr client, byte* args) => Dispatch("dumpsig", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpSigElem", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpSigElem(IntPtr client, byte* args) => Dispatch("dumpsigelem", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpsigelem", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpsigelem(IntPtr client, byte* args) => Dispatch("dumpsigelem", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpStack", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpStack(IntPtr client, byte* args) => Dispatch("dumpstack", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpstack", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpstack(IntPtr client, byte* args) => Dispatch("dumpstack", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpStackObjects", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpStackObjects(IntPtr client, byte* args) => Dispatch("dumpstackobjects", args);
    [UnmanagedCallersOnly(EntryPoint = "dso", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dso(IntPtr client, byte* args) => Dispatch("dumpstackobjects", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpstackobjects", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpstackobjects(IntPtr client, byte* args) => Dispatch("dumpstackobjects", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpVC", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpVC(IntPtr client, byte* args) => Dispatch("dumpvc", args);
    [UnmanagedCallersOnly(EntryPoint = "dumpvc", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dumpvc(IntPtr client, byte* args) => Dispatch("dumpvc", args);

    [UnmanagedCallersOnly(EntryPoint = "EEHeap", CallConvs = [typeof(CallConvStdcall)])]
    private static int EEHeap(IntPtr client, byte* args) => Dispatch("eeheap", args);
    [UnmanagedCallersOnly(EntryPoint = "eeheap", CallConvs = [typeof(CallConvStdcall)])]
    private static int Eeheap(IntPtr client, byte* args) => Dispatch("eeheap", args);

    [UnmanagedCallersOnly(EntryPoint = "EEStack", CallConvs = [typeof(CallConvStdcall)])]
    private static int EEStack(IntPtr client, byte* args) => Dispatch("eestack", args);
    [UnmanagedCallersOnly(EntryPoint = "eestack", CallConvs = [typeof(CallConvStdcall)])]
    private static int Eestack(IntPtr client, byte* args) => Dispatch("eestack", args);

    [UnmanagedCallersOnly(EntryPoint = "EEVersion", CallConvs = [typeof(CallConvStdcall)])]
    private static int EEVersion(IntPtr client, byte* args) => Dispatch("eeversion", args);
    [UnmanagedCallersOnly(EntryPoint = "eeversion", CallConvs = [typeof(CallConvStdcall)])]
    private static int Eeversion(IntPtr client, byte* args) => Dispatch("eeversion", args);

    [UnmanagedCallersOnly(EntryPoint = "EHInfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int EHInfo(IntPtr client, byte* args) => Dispatch("ehinfo", args);
    [UnmanagedCallersOnly(EntryPoint = "ehinfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int Ehinfo(IntPtr client, byte* args) => Dispatch("ehinfo", args);
    [UnmanagedCallersOnly(EntryPoint = "Ehinfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int EhinfoMixed(IntPtr client, byte* args) => Dispatch("ehinfo", args);

    [UnmanagedCallersOnly(EntryPoint = "enummem", CallConvs = [typeof(CallConvStdcall)])]
    private static int Enummem(IntPtr client, byte* args) => Dispatch("enummem", args);

    [UnmanagedCallersOnly(EntryPoint = "FinalizeQueue", CallConvs = [typeof(CallConvStdcall)])]
    private static int FinalizeQueue(IntPtr client, byte* args) => Dispatch("finalizequeue", args);
    [UnmanagedCallersOnly(EntryPoint = "finalizequeue", CallConvs = [typeof(CallConvStdcall)])]
    private static int Finalizequeue(IntPtr client, byte* args) => Dispatch("finalizequeue", args);
    [UnmanagedCallersOnly(EntryPoint = "fq", CallConvs = [typeof(CallConvStdcall)])]
    private static int Fq(IntPtr client, byte* args) => Dispatch("finalizequeue", args);

    [UnmanagedCallersOnly(EntryPoint = "FindAppDomain", CallConvs = [typeof(CallConvStdcall)])]
    private static int FindAppDomain(IntPtr client, byte* args) => Dispatch("findappdomain", args);
    [UnmanagedCallersOnly(EntryPoint = "findappdomain", CallConvs = [typeof(CallConvStdcall)])]
    private static int Findappdomain(IntPtr client, byte* args) => Dispatch("findappdomain", args);
    [UnmanagedCallersOnly(EntryPoint = "Findappdomain", CallConvs = [typeof(CallConvStdcall)])]
    private static int FindappdomainMixed(IntPtr client, byte* args) => Dispatch("findappdomain", args);

    [UnmanagedCallersOnly(EntryPoint = "FindRoots", CallConvs = [typeof(CallConvStdcall)])]
    private static int FindRoots(IntPtr client, byte* args) => Dispatch("findroots", args);
    [UnmanagedCallersOnly(EntryPoint = "findroots", CallConvs = [typeof(CallConvStdcall)])]
    private static int Findroots(IntPtr client, byte* args) => Dispatch("findroots", args);

    [UnmanagedCallersOnly(EntryPoint = "GCHandleLeaks", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCHandleLeaks(IntPtr client, byte* args) => Dispatch("gchandleleaks", args);
    [UnmanagedCallersOnly(EntryPoint = "gchandleleaks", CallConvs = [typeof(CallConvStdcall)])]
    private static int Gchandleleaks(IntPtr client, byte* args) => Dispatch("gchandleleaks", args);
    [UnmanagedCallersOnly(EntryPoint = "Gchandleleaks", CallConvs = [typeof(CallConvStdcall)])]
    private static int GchandleleaksMixed(IntPtr client, byte* args) => Dispatch("gchandleleaks", args);
    [UnmanagedCallersOnly(EntryPoint = "GCHandleleaks", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCHandleleaksMixed(IntPtr client, byte* args) => Dispatch("gchandleleaks", args);

    [UnmanagedCallersOnly(EntryPoint = "GCHandles", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCHandles(IntPtr client, byte* args) => Dispatch("gchandles", args);
    [UnmanagedCallersOnly(EntryPoint = "gchandles", CallConvs = [typeof(CallConvStdcall)])]
    private static int Gchandles(IntPtr client, byte* args) => Dispatch("gchandles", args);

    [UnmanagedCallersOnly(EntryPoint = "GCHeapStat", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCHeapStat(IntPtr client, byte* args) => Dispatch("gcheapstat", args);
    [UnmanagedCallersOnly(EntryPoint = "gcheapstat", CallConvs = [typeof(CallConvStdcall)])]
    private static int Gcheapstat(IntPtr client, byte* args) => Dispatch("gcheapstat", args);
    [UnmanagedCallersOnly(EntryPoint = "GcHeapStat", CallConvs = [typeof(CallConvStdcall)])]
    private static int GcHeapStat(IntPtr client, byte* args) => Dispatch("gcheapstat", args);
    [UnmanagedCallersOnly(EntryPoint = "heapstat", CallConvs = [typeof(CallConvStdcall)])]
    private static int Heapstat(IntPtr client, byte* args) => Dispatch("gcheapstat", args);
    [UnmanagedCallersOnly(EntryPoint = "HeapStat", CallConvs = [typeof(CallConvStdcall)])]
    private static int HeapStat(IntPtr client, byte* args) => Dispatch("gcheapstat", args);

    [UnmanagedCallersOnly(EntryPoint = "GCInfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCInfo(IntPtr client, byte* args) => Dispatch("gcinfo", args);
    [UnmanagedCallersOnly(EntryPoint = "gcinfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int Gcinfo(IntPtr client, byte* args) => Dispatch("gcinfo", args);

    [UnmanagedCallersOnly(EntryPoint = "GCRoot", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCRoot(IntPtr client, byte* args) => Dispatch("gcroot", args);
    [UnmanagedCallersOnly(EntryPoint = "gcroot", CallConvs = [typeof(CallConvStdcall)])]
    private static int Gcroot(IntPtr client, byte* args) => Dispatch("gcroot", args);

    [UnmanagedCallersOnly(EntryPoint = "GCWhere", CallConvs = [typeof(CallConvStdcall)])]
    private static int GCWhere(IntPtr client, byte* args) => Dispatch("gcwhere", args);
    [UnmanagedCallersOnly(EntryPoint = "gcwhere", CallConvs = [typeof(CallConvStdcall)])]
    private static int Gcwhere(IntPtr client, byte* args) => Dispatch("gcwhere", args);
    [UnmanagedCallersOnly(EntryPoint = "GcWhere", CallConvs = [typeof(CallConvStdcall)])]
    private static int GcWhere(IntPtr client, byte* args) => Dispatch("gcwhere", args);

    [UnmanagedCallersOnly(EntryPoint = "Help", CallConvs = [typeof(CallConvStdcall)])]
    private static int Help(IntPtr client, byte* args) => Dispatch("soshelp", args);
    [UnmanagedCallersOnly(EntryPoint = "help", CallConvs = [typeof(CallConvStdcall)])]
    private static int HelpLower(IntPtr client, byte* args) => Dispatch("soshelp", args);
    [UnmanagedCallersOnly(EntryPoint = "soshelp", CallConvs = [typeof(CallConvStdcall)])]
    private static int Soshelp(IntPtr client, byte* args) => Dispatch("soshelp", args);

    [UnmanagedCallersOnly(EntryPoint = "HistClear", CallConvs = [typeof(CallConvStdcall)])]
    private static int HistClear(IntPtr client, byte* args) => Dispatch("histclear", args);
    [UnmanagedCallersOnly(EntryPoint = "histclear", CallConvs = [typeof(CallConvStdcall)])]
    private static int Histclear(IntPtr client, byte* args) => Dispatch("histclear", args);

    [UnmanagedCallersOnly(EntryPoint = "HistInit", CallConvs = [typeof(CallConvStdcall)])]
    private static int HistInit(IntPtr client, byte* args) => Dispatch("histinit", args);
    [UnmanagedCallersOnly(EntryPoint = "histinit", CallConvs = [typeof(CallConvStdcall)])]
    private static int Histinit(IntPtr client, byte* args) => Dispatch("histinit", args);

    [UnmanagedCallersOnly(EntryPoint = "HistObj", CallConvs = [typeof(CallConvStdcall)])]
    private static int HistObj(IntPtr client, byte* args) => Dispatch("histobj", args);
    [UnmanagedCallersOnly(EntryPoint = "histobj", CallConvs = [typeof(CallConvStdcall)])]
    private static int Histobj(IntPtr client, byte* args) => Dispatch("histobj", args);

    [UnmanagedCallersOnly(EntryPoint = "HistObjFind", CallConvs = [typeof(CallConvStdcall)])]
    private static int HistObjFind(IntPtr client, byte* args) => Dispatch("histobjfind", args);
    [UnmanagedCallersOnly(EntryPoint = "histobjfind", CallConvs = [typeof(CallConvStdcall)])]
    private static int Histobjfind(IntPtr client, byte* args) => Dispatch("histobjfind", args);
    [UnmanagedCallersOnly(EntryPoint = "hof", CallConvs = [typeof(CallConvStdcall)])]
    private static int Hof(IntPtr client, byte* args) => Dispatch("histobjfind", args);

    [UnmanagedCallersOnly(EntryPoint = "HistRoot", CallConvs = [typeof(CallConvStdcall)])]
    private static int HistRoot(IntPtr client, byte* args) => Dispatch("histroot", args);
    [UnmanagedCallersOnly(EntryPoint = "histroot", CallConvs = [typeof(CallConvStdcall)])]
    private static int Histroot(IntPtr client, byte* args) => Dispatch("histroot", args);

    [UnmanagedCallersOnly(EntryPoint = "HistStats", CallConvs = [typeof(CallConvStdcall)])]
    private static int HistStats(IntPtr client, byte* args) => Dispatch("histstats", args);
    [UnmanagedCallersOnly(EntryPoint = "histstats", CallConvs = [typeof(CallConvStdcall)])]
    private static int Histstats(IntPtr client, byte* args) => Dispatch("histstats", args);

    [UnmanagedCallersOnly(EntryPoint = "IP2MD", CallConvs = [typeof(CallConvStdcall)])]
    private static int IP2MD(IntPtr client, byte* args) => Dispatch("ip2md", args);
    [UnmanagedCallersOnly(EntryPoint = "ip2md", CallConvs = [typeof(CallConvStdcall)])]
    private static int Ip2md(IntPtr client, byte* args) => Dispatch("ip2md", args);

    [UnmanagedCallersOnly(EntryPoint = "ListNearObj", CallConvs = [typeof(CallConvStdcall)])]
    private static int ListNearObj(IntPtr client, byte* args) => Dispatch("listnearobj", args);
    [UnmanagedCallersOnly(EntryPoint = "listnearobj", CallConvs = [typeof(CallConvStdcall)])]
    private static int Listnearobj(IntPtr client, byte* args) => Dispatch("listnearobj", args);
    [UnmanagedCallersOnly(EntryPoint = "lno", CallConvs = [typeof(CallConvStdcall)])]
    private static int Lno(IntPtr client, byte* args) => Dispatch("listnearobj", args);

    [UnmanagedCallersOnly(EntryPoint = "logging", CallConvs = [typeof(CallConvStdcall)])]
    private static int Logging(IntPtr client, byte* args) => Dispatch("logging", args);

    [UnmanagedCallersOnly(EntryPoint = "maddress", CallConvs = [typeof(CallConvStdcall)])]
    private static int Maddress(IntPtr client, byte* args) => Dispatch("maddress", args);

    [UnmanagedCallersOnly(EntryPoint = "MinidumpMode", CallConvs = [typeof(CallConvStdcall)])]
    private static int MinidumpMode(IntPtr client, byte* args) => Dispatch("minidumpmode", args);
    [UnmanagedCallersOnly(EntryPoint = "minidumpmode", CallConvs = [typeof(CallConvStdcall)])]
    private static int Minidumpmode(IntPtr client, byte* args) => Dispatch("minidumpmode", args);
    [UnmanagedCallersOnly(EntryPoint = "Minidumpmode", CallConvs = [typeof(CallConvStdcall)])]
    private static int MinidumpmodeMixed(IntPtr client, byte* args) => Dispatch("minidumpmode", args);

    [UnmanagedCallersOnly(EntryPoint = "settings", CallConvs = [typeof(CallConvStdcall)])]
    private static int Settings(IntPtr client, byte* args) => Dispatch("settings", args);

    [UnmanagedCallersOnly(EntryPoint = "Name2EE", CallConvs = [typeof(CallConvStdcall)])]
    private static int Name2EE(IntPtr client, byte* args) => Dispatch("name2ee", args);
    [UnmanagedCallersOnly(EntryPoint = "name2ee", CallConvs = [typeof(CallConvStdcall)])]
    private static int Name2ee(IntPtr client, byte* args) => Dispatch("name2ee", args);

    [UnmanagedCallersOnly(EntryPoint = "ObjSize", CallConvs = [typeof(CallConvStdcall)])]
    private static int ObjSize(IntPtr client, byte* args) => Dispatch("objsize", args);
    [UnmanagedCallersOnly(EntryPoint = "objsize", CallConvs = [typeof(CallConvStdcall)])]
    private static int Objsize(IntPtr client, byte* args) => Dispatch("objsize", args);

    [UnmanagedCallersOnly(EntryPoint = "PathTo", CallConvs = [typeof(CallConvStdcall)])]
    private static int PathTo(IntPtr client, byte* args) => Dispatch("pathto", args);
    [UnmanagedCallersOnly(EntryPoint = "pathto", CallConvs = [typeof(CallConvStdcall)])]
    private static int Pathto(IntPtr client, byte* args) => Dispatch("pathto", args);

    [UnmanagedCallersOnly(EntryPoint = "PrintException", CallConvs = [typeof(CallConvStdcall)])]
    private static int PrintException(IntPtr client, byte* args) => Dispatch("printexception", args);
    [UnmanagedCallersOnly(EntryPoint = "pe", CallConvs = [typeof(CallConvStdcall)])]
    private static int Pe(IntPtr client, byte* args) => Dispatch("printexception", args);
    [UnmanagedCallersOnly(EntryPoint = "printexception", CallConvs = [typeof(CallConvStdcall)])]
    private static int Printexception(IntPtr client, byte* args) => Dispatch("printexception", args);
    [UnmanagedCallersOnly(EntryPoint = "Printexception", CallConvs = [typeof(CallConvStdcall)])]
    private static int PrintexceptionMixed(IntPtr client, byte* args) => Dispatch("printexception", args);

    [UnmanagedCallersOnly(EntryPoint = "processor", CallConvs = [typeof(CallConvStdcall)])]
    private static int Processor(IntPtr client, byte* args) => Dispatch("processor", args);

    [UnmanagedCallersOnly(EntryPoint = "RCWCleanupList", CallConvs = [typeof(CallConvStdcall)])]
    private static int RCWCleanupList(IntPtr client, byte* args) => Dispatch("rcwcleanuplist", args);
    [UnmanagedCallersOnly(EntryPoint = "rcwcleanuplist", CallConvs = [typeof(CallConvStdcall)])]
    private static int Rcwcleanuplist(IntPtr client, byte* args) => Dispatch("rcwcleanuplist", args);
    [UnmanagedCallersOnly(EntryPoint = "Rcwcleanuplist", CallConvs = [typeof(CallConvStdcall)])]
    private static int RcwcleanuplistMixed(IntPtr client, byte* args) => Dispatch("rcwcleanuplist", args);

    [UnmanagedCallersOnly(EntryPoint = "runtimes", CallConvs = [typeof(CallConvStdcall)])]
    private static int Runtimes(IntPtr client, byte* args) => Dispatch("runtimes", args);

    [UnmanagedCallersOnly(EntryPoint = "SaveAllModules", CallConvs = [typeof(CallConvStdcall)])]
    private static int SaveAllModules(IntPtr client, byte* args) => Dispatch("saveallmodules", args);
    [UnmanagedCallersOnly(EntryPoint = "saveallmodules", CallConvs = [typeof(CallConvStdcall)])]
    private static int Saveallmodules(IntPtr client, byte* args) => Dispatch("saveallmodules", args);

    [UnmanagedCallersOnly(EntryPoint = "SaveModule", CallConvs = [typeof(CallConvStdcall)])]
    private static int SaveModule(IntPtr client, byte* args) => Dispatch("savemodule", args);
    [UnmanagedCallersOnly(EntryPoint = "savemodule", CallConvs = [typeof(CallConvStdcall)])]
    private static int Savemodule(IntPtr client, byte* args) => Dispatch("savemodule", args);

    [UnmanagedCallersOnly(EntryPoint = "SetClrPath", CallConvs = [typeof(CallConvStdcall)])]
    private static int SetClrPath(IntPtr client, byte* args) => Dispatch("setclrpath", args);
    [UnmanagedCallersOnly(EntryPoint = "setclrpath", CallConvs = [typeof(CallConvStdcall)])]
    private static int Setclrpath(IntPtr client, byte* args) => Dispatch("setclrpath", args);

    [UnmanagedCallersOnly(EntryPoint = "SetSymbolServer", CallConvs = [typeof(CallConvStdcall)])]
    private static int SetSymbolServer(IntPtr client, byte* args) => Dispatch("setsymbolserver", args);
    [UnmanagedCallersOnly(EntryPoint = "setsymbolserver", CallConvs = [typeof(CallConvStdcall)])]
    private static int Setsymbolserver(IntPtr client, byte* args) => Dispatch("setsymbolserver", args);

    [UnmanagedCallersOnly(EntryPoint = "sizestats", CallConvs = [typeof(CallConvStdcall)])]
    private static int Sizestats(IntPtr client, byte* args) => Dispatch("sizestats", args);

    [UnmanagedCallersOnly(EntryPoint = "SOSFlush", CallConvs = [typeof(CallConvStdcall)])]
    private static int SOSFlush(IntPtr client, byte* args) => Dispatch("sosflush", args);
    [UnmanagedCallersOnly(EntryPoint = "sosflush", CallConvs = [typeof(CallConvStdcall)])]
    private static int Sosflush(IntPtr client, byte* args) => Dispatch("sosflush", args);

    [UnmanagedCallersOnly(EntryPoint = "SOSStatus", CallConvs = [typeof(CallConvStdcall)])]
    private static int SOSStatus(IntPtr client, byte* args) => Dispatch("sosstatus", args);
    [UnmanagedCallersOnly(EntryPoint = "sosstatus", CallConvs = [typeof(CallConvStdcall)])]
    private static int Sosstatus(IntPtr client, byte* args) => Dispatch("sosstatus", args);

    [UnmanagedCallersOnly(EntryPoint = "SyncBlk", CallConvs = [typeof(CallConvStdcall)])]
    private static int SyncBlk(IntPtr client, byte* args) => Dispatch("syncblk", args);
    [UnmanagedCallersOnly(EntryPoint = "syncblk", CallConvs = [typeof(CallConvStdcall)])]
    private static int Syncblk(IntPtr client, byte* args) => Dispatch("syncblk", args);

    [UnmanagedCallersOnly(EntryPoint = "ThreadPool", CallConvs = [typeof(CallConvStdcall)])]
    private static int ThreadPool(IntPtr client, byte* args) => Dispatch("threadpool", args);
    [UnmanagedCallersOnly(EntryPoint = "threadpool", CallConvs = [typeof(CallConvStdcall)])]
    private static int Threadpool(IntPtr client, byte* args) => Dispatch("threadpool", args);
    [UnmanagedCallersOnly(EntryPoint = "tp", CallConvs = [typeof(CallConvStdcall)])]
    private static int Tp(IntPtr client, byte* args) => Dispatch("threadpool", args);

    [UnmanagedCallersOnly(EntryPoint = "Threads", CallConvs = [typeof(CallConvStdcall)])]
    private static int Threads(IntPtr client, byte* args) => Dispatch("clrthreads", args);
    [UnmanagedCallersOnly(EntryPoint = "t", CallConvs = [typeof(CallConvStdcall)])]
    private static int T(IntPtr client, byte* args) => Dispatch("clrthreads", args);
    [UnmanagedCallersOnly(EntryPoint = "threads", CallConvs = [typeof(CallConvStdcall)])]
    private static int ThreadsLower(IntPtr client, byte* args) => Dispatch("clrthreads", args);
    [UnmanagedCallersOnly(EntryPoint = "clrthreads", CallConvs = [typeof(CallConvStdcall)])]
    private static int Clrthreads(IntPtr client, byte* args) => Dispatch("clrthreads", args);

    [UnmanagedCallersOnly(EntryPoint = "ThreadState", CallConvs = [typeof(CallConvStdcall)])]
    private static int ThreadState(IntPtr client, byte* args) => Dispatch("threadstate", args);
    [UnmanagedCallersOnly(EntryPoint = "threadstate", CallConvs = [typeof(CallConvStdcall)])]
    private static int Threadstate(IntPtr client, byte* args) => Dispatch("threadstate", args);

    [UnmanagedCallersOnly(EntryPoint = "Token2EE", CallConvs = [typeof(CallConvStdcall)])]
    private static int Token2EE(IntPtr client, byte* args) => Dispatch("token2ee", args);
    [UnmanagedCallersOnly(EntryPoint = "token2ee", CallConvs = [typeof(CallConvStdcall)])]
    private static int Token2ee(IntPtr client, byte* args) => Dispatch("token2ee", args);

    [UnmanagedCallersOnly(EntryPoint = "TraverseHeap", CallConvs = [typeof(CallConvStdcall)])]
    private static int TraverseHeap(IntPtr client, byte* args) => Dispatch("traverseheap", args);
    [UnmanagedCallersOnly(EntryPoint = "traverseheap", CallConvs = [typeof(CallConvStdcall)])]
    private static int Traverseheap(IntPtr client, byte* args) => Dispatch("traverseheap", args);
    [UnmanagedCallersOnly(EntryPoint = "Traverseheap", CallConvs = [typeof(CallConvStdcall)])]
    private static int TraverseheapMixed(IntPtr client, byte* args) => Dispatch("traverseheap", args);

    [UnmanagedCallersOnly(EntryPoint = "u", CallConvs = [typeof(CallConvStdcall)])]
    private static int U(IntPtr client, byte* args) => Dispatch("clru", args);
    [UnmanagedCallersOnly(EntryPoint = "U", CallConvs = [typeof(CallConvStdcall)])]
    private static int UUpper(IntPtr client, byte* args) => Dispatch("clru", args);
    [UnmanagedCallersOnly(EntryPoint = "clru", CallConvs = [typeof(CallConvStdcall)])]
    private static int Clru(IntPtr client, byte* args) => Dispatch("clru", args);

    [UnmanagedCallersOnly(EntryPoint = "VerifyHeap", CallConvs = [typeof(CallConvStdcall)])]
    private static int VerifyHeap(IntPtr client, byte* args) => Dispatch("verifyheap", args);
    [UnmanagedCallersOnly(EntryPoint = "verifyheap", CallConvs = [typeof(CallConvStdcall)])]
    private static int Verifyheap(IntPtr client, byte* args) => Dispatch("verifyheap", args);
    [UnmanagedCallersOnly(EntryPoint = "Verifyheap", CallConvs = [typeof(CallConvStdcall)])]
    private static int VerifyheapMixed(IntPtr client, byte* args) => Dispatch("verifyheap", args);
    [UnmanagedCallersOnly(EntryPoint = "vh", CallConvs = [typeof(CallConvStdcall)])]
    private static int Vh(IntPtr client, byte* args) => Dispatch("verifyheap", args);

    [UnmanagedCallersOnly(EntryPoint = "VerifyObj", CallConvs = [typeof(CallConvStdcall)])]
    private static int VerifyObj(IntPtr client, byte* args) => Dispatch("verifyobj", args);
    [UnmanagedCallersOnly(EntryPoint = "verifyobj", CallConvs = [typeof(CallConvStdcall)])]
    private static int Verifyobj(IntPtr client, byte* args) => Dispatch("verifyobj", args);
    [UnmanagedCallersOnly(EntryPoint = "vo", CallConvs = [typeof(CallConvStdcall)])]
    private static int Vo(IntPtr client, byte* args) => Dispatch("verifyobj", args);

    [UnmanagedCallersOnly(EntryPoint = "VMMap", CallConvs = [typeof(CallConvStdcall)])]
    private static int VMMap(IntPtr client, byte* args) => Dispatch("vmmap", args);
    [UnmanagedCallersOnly(EntryPoint = "vmmap", CallConvs = [typeof(CallConvStdcall)])]
    private static int Vmmap(IntPtr client, byte* args) => Dispatch("vmmap", args);

    [UnmanagedCallersOnly(EntryPoint = "VMStat", CallConvs = [typeof(CallConvStdcall)])]
    private static int VMStat(IntPtr client, byte* args) => Dispatch("vmstat", args);
    [UnmanagedCallersOnly(EntryPoint = "vmstat", CallConvs = [typeof(CallConvStdcall)])]
    private static int Vmstat(IntPtr client, byte* args) => Dispatch("vmstat", args);

    // Additional managed-only commands for convenience in WinDbg
    [UnmanagedCallersOnly(EntryPoint = "DumpConcurrentDictionary", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpConcurrentDictionary(IntPtr client, byte* args) => Dispatch("dcd", args);
    [UnmanagedCallersOnly(EntryPoint = "dcd", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dcd(IntPtr client, byte* args) => Dispatch("dcd", args);

    [UnmanagedCallersOnly(EntryPoint = "DumpConcurrentQueue", CallConvs = [typeof(CallConvStdcall)])]
    private static int DumpConcurrentQueue(IntPtr client, byte* args) => Dispatch("dcq", args);
    [UnmanagedCallersOnly(EntryPoint = "dcq", CallConvs = [typeof(CallConvStdcall)])]
    private static int Dcq(IntPtr client, byte* args) => Dispatch("dcq", args);

    [UnmanagedCallersOnly(EntryPoint = "ParallelStacks", CallConvs = [typeof(CallConvStdcall)])]
    private static int ParallelStacks(IntPtr client, byte* args) => Dispatch("pstacks", args);
    [UnmanagedCallersOnly(EntryPoint = "pstacks", CallConvs = [typeof(CallConvStdcall)])]
    private static int Pstacks(IntPtr client, byte* args) => Dispatch("pstacks", args);

    [UnmanagedCallersOnly(EntryPoint = "TaskState", CallConvs = [typeof(CallConvStdcall)])]
    private static int TaskState(IntPtr client, byte* args) => Dispatch("tstate", args);
    [UnmanagedCallersOnly(EntryPoint = "tstate", CallConvs = [typeof(CallConvStdcall)])]
    private static int Tstate(IntPtr client, byte* args) => Dispatch("tstate", args);

    [UnmanagedCallersOnly(EntryPoint = "TimerInfo", CallConvs = [typeof(CallConvStdcall)])]
    private static int TimerInfo(IntPtr client, byte* args) => Dispatch("ti", args);
    [UnmanagedCallersOnly(EntryPoint = "ti", CallConvs = [typeof(CallConvStdcall)])]
    private static int Ti(IntPtr client, byte* args) => Dispatch("ti", args);

    [UnmanagedCallersOnly(EntryPoint = "ThreadQueue", CallConvs = [typeof(CallConvStdcall)])]
    private static int ThreadQueue(IntPtr client, byte* args) => Dispatch("tq", args);
    [UnmanagedCallersOnly(EntryPoint = "tq", CallConvs = [typeof(CallConvStdcall)])]
    private static int Tq(IntPtr client, byte* args) => Dispatch("tq", args);
}
