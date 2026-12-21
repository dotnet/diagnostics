// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Managed implementation of <see cref="IDebuggerServices"/> directly wrapping WinDbg/CDB's DbgEng COM interfaces.
/// Replaces the native C++ DbgEngServices class in src/SOS/Strike/dbgengservices.cpp.
/// </summary>
internal sealed unsafe partial class DbgEngDebuggerServices :
    IDebuggerServices,
    IRemoteMemoryService,
    IThreadStackTraceService,
    INativeDebuggerExpressionService,
    INativeDebuggerDumpService
{
    private const uint DEBUG_STATUS_MASK = 0x1F;
    private const uint DEBUG_STATUS_NO_CHANGE = 0;
    private const uint VER_PLATFORM_UNIX = 10;

    private static readonly byte[] s_percentS = "%s\0"u8.ToArray();
    private static readonly byte[] s_getVersionInfo = "\\\0"u8.ToArray();
    private static readonly byte[] s_getVersionString = "\\StringFileInfo\\040904B0\\FileVersion\0"u8.ToArray();

    private readonly HostServices _hostServices;
    private readonly INativeDebugClient _client;
    private readonly INativeDebugControl2 _control;
    private readonly INativeDebugDataSpaces _data;
    private readonly INativeDebugSymbols2 _symbols;
    private readonly INativeDebugSystemObjects _system;
    private readonly INativeDebugAdvanced _advanced;
    private readonly INativeModelObject? _settings;
    private readonly INativeDebugSymbols3? _debugSymbols;
    private readonly INativeDebugAdvanced2? _debugAdvanced;
    private readonly EventCallbacks _eventCallbacks;

    private bool _flushNeeded;
    private int _disposed;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    public INativeDebugSymbols3? DebugSymbols
    {
        get
        {
            ThrowIfDisposed();
            return _debugSymbols;
        }
    }

    public INativeDebugAdvanced2? DebugAdvanced
    {
        get
        {
            ThrowIfDisposed();
            return _debugAdvanced;
        }
    }

    private DbgEngDebuggerServices(
        HostServices hostServices,
        INativeDebugClient client,
        INativeDebugControl2 control,
        INativeDebugDataSpaces data,
        INativeDebugSymbols2 symbols,
        INativeDebugSystemObjects system,
        INativeDebugAdvanced advanced,
        INativeModelObject? settings,
        INativeDebugSymbols3? debugSymbols,
        INativeDebugAdvanced2? debugAdvanced)
    {
        _hostServices = hostServices;
        _client = client;
        _control = control;
        _data = data;
        _symbols = symbols;
        _system = system;
        _advanced = advanced;
        _settings = settings;
        _debugSymbols = debugSymbols;
        _debugAdvanced = debugAdvanced;
        _eventCallbacks = new EventCallbacks(this);
    }

    internal static DbgEngDebuggerServices Create(HostServices hostServices, INativeDebugClient debugClient)
    {
        INativeModelObject? settings = null;

        try
        {
            INativeDebugControl2 control = debugClient as INativeDebugControl2
                ?? throw new InvalidCastException("Failed to query IDebugControl2 from debugger client.");
            INativeDebugDataSpaces data = debugClient as INativeDebugDataSpaces
                ?? throw new InvalidCastException("Failed to query IDebugDataSpaces from debugger client.");
            INativeDebugSymbols2 symbols = debugClient as INativeDebugSymbols2
                ?? throw new InvalidCastException("Failed to query IDebugSymbols2 from debugger client.");
            INativeDebugSystemObjects system = debugClient as INativeDebugSystemObjects
                ?? throw new InvalidCastException("Failed to query IDebugSystemObjects from debugger client.");
            INativeDebugAdvanced advanced = debugClient as INativeDebugAdvanced
                ?? throw new InvalidCastException("Failed to query IDebugAdvanced from debugger client.");

            settings = TryAcquireDebuggerSettings(debugClient);

            DbgEngDebuggerServices services = new(
                hostServices,
                debugClient,
                control,
                data,
                symbols,
                system,
                advanced,
                settings,
                debugClient as INativeDebugSymbols3,
                debugClient as INativeDebugAdvanced2);

            int hr = debugClient.SetEventCallbacks(services._eventCallbacks);
            if (hr < 0)
            {
                services.Dispose();
                Marshal.ThrowExceptionForHR(hr);
            }

            return services;
        }
        catch
        {
            ReleaseUnique(settings);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.SetEventCallbacks(null);

        ReleaseUnique(_settings);
    }

    private static T? WrapUniqueAndRelease<T>(IntPtr punk) where T : class
    {
        if (punk == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return UniqueComInterfaceMarshaller<T>.ConvertToManaged((void*)punk);
        }
        finally
        {
            Marshal.Release(punk);
        }
    }

    private static void ReleaseUnique(object? proxy)
    {
        if (proxy is ComObject comObject)
        {
            ComWrapper.FinalReleaseUniqueProxy(comObject);
        }
    }

    private static INativeModelObject? TryAcquireDebuggerSettings(INativeDebugClient debugClient)
    {
        if (debugClient is not INativeHostDataModelAccess dataModelAccess)
        {
            return null;
        }

        INativeDataModelManager? manager = null;
        INativeModelObject? rootNamespace = null;
        INativeModelObject? debugger = null;
        try
        {
            if (dataModelAccess.GetDataModel(out IntPtr managerPtr, out IntPtr hostPtr) < 0)
            {
                return null;
            }
            if (hostPtr != IntPtr.Zero)
            {
                Marshal.Release(hostPtr);
            }
            manager = WrapUniqueAndRelease<INativeDataModelManager>(managerPtr);
            if (manager is null)
            {
                return null;
            }
            if (manager.GetRootNamespace(out IntPtr rootPtr) < 0)
            {
                return null;
            }
            rootNamespace = WrapUniqueAndRelease<INativeModelObject>(rootPtr);
            if (rootNamespace is null)
            {
                return null;
            }

            fixed (char* debuggerKey = "Debugger")
            {
                if (rootNamespace.GetKeyValue(debuggerKey, out IntPtr debuggerPtr, null) < 0)
                {
                    return null;
                }
                debugger = WrapUniqueAndRelease<INativeModelObject>(debuggerPtr);
            }
            if (debugger is null)
            {
                return null;
            }

            fixed (char* settingsKey = "Settings")
            {
                if (debugger.GetKeyValue(settingsKey, out IntPtr settingsPtr, null) < 0)
                {
                    return null;
                }
                return WrapUniqueAndRelease<INativeModelObject>(settingsPtr);
            }
        }
        finally
        {
            ReleaseUnique(debugger);
            ReleaseUnique(rootNamespace);
            ReleaseUnique(manager);
        }
    }

    #region IDebuggerServices

    public HResult GetOperatingSystem(out DebuggerOperatingSystem operatingSystem)
    {
        ThrowIfDisposed();
        operatingSystem = DebuggerOperatingSystem.Windows;
        if (_control.GetSystemVersion(out uint platformId, out _, out _, null, 0, null, out _, null, 0, null) >= 0 &&
            platformId == VER_PLATFORM_UNIX)
        {
            operatingSystem = DebuggerOperatingSystem.Linux;
        }
        return HResult.S_OK;
    }

    public HResult GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier)
    {
        ThrowIfDisposed();
        return _control.GetDebuggeeType(out debugClass, out qualifier);
    }

    public HResult GetProcessorType(out IMAGE_FILE_MACHINE type)
    {
        ThrowIfDisposed();
        HResult hr = _control.GetExecutingProcessorType(out type);
        if (hr.IsOK && type == IMAGE_FILE_MACHINE.ARM64EC)
        {
            type = IMAGE_FILE_MACHINE.AMD64;
        }
        return hr;
    }

    public HResult AddCommand(string command, string help, IEnumerable<string> aliases)
    {
        ThrowIfDisposed();
        return HResult.S_OK;
    }

    public void OutputString(DEBUG_OUTPUT mask, string message)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(message);
        byte[] messageBytes = Encoding.ASCII.GetBytes(message + "\0");
        fixed (byte* formatPtr = s_percentS)
        fixed (byte* messagePtr = messageBytes)
        {
            byte* argPtr = messagePtr;
            _control.OutputVaList(mask, formatPtr, (IntPtr)(&argPtr));
        }
    }

    public HResult ReadVirtual(ulong offset, Span<byte> buffer, out int bytesRead)
    {
        ThrowIfDisposed();
        fixed (byte* bufferPtr = buffer)
        {
            return _data.ReadVirtual(offset, bufferPtr, (uint)buffer.Length, out bytesRead);
        }
    }

    public HResult WriteVirtual(ulong offset, Span<byte> buffer, out int bytesWritten)
    {
        ThrowIfDisposed();
        fixed (byte* bufferPtr = buffer)
        {
            return _data.WriteVirtual(offset, bufferPtr, (uint)buffer.Length, out bytesWritten);
        }
    }

    public HResult GetNumberModules(out uint loaded, out uint unloaded)
    {
        ThrowIfDisposed();
        return _symbols.GetNumberModules(out loaded, out unloaded);
    }

    public HResult GetModuleName(int index, out string imageName)
    {
        ThrowIfDisposed();
        imageName = null!;
        byte[] imageNameBuffer = new byte[1024];
        while (true)
        {
            fixed (byte* imageNameBufferPtr = imageNameBuffer)
            {
                uint imageNameSize = 0;
                HResult hr = _symbols.GetModuleNames(
                    (uint)index,
                    0,
                    imageNameBufferPtr,
                    (uint)imageNameBuffer.Length,
                    &imageNameSize,
                    null,
                    0,
                    null,
                    null,
                    0,
                    null);

                if (hr == HResult.S_FALSE && imageNameSize > (uint)imageNameBuffer.Length)
                {
                    imageNameBuffer = new byte[imageNameSize];
                    continue;
                }

                if (hr >= HResult.S_OK)
                {
                    if (imageNameSize > 0)
                    {
                        int length = Math.Min((int)imageNameSize - 1, imageNameBuffer.Length);
                        imageName = Encoding.ASCII.GetString(imageNameBufferPtr, length);
                    }
                    else
                    {
                        hr = HResult.E_INVALIDARG;
                    }
                }
                return hr;
            }
        }
    }

    public HResult GetModuleInfo(int index, out ulong moduleBase, out ulong moduleSize, out uint timestamp, out uint checksum)
    {
        ThrowIfDisposed();
        moduleSize = 0;
        timestamp = 0;
        checksum = 0;

        HResult hr = _symbols.GetModuleByIndex((uint)index, out moduleBase);
        if (!hr.IsOK)
        {
            return hr;
        }

        ulong baseAddr = moduleBase;
        DEBUG_MODULE_PARAMETERS parameters = default;
        hr = _symbols.GetModuleParameters(1, &baseAddr, 0, &parameters);
        if (hr.IsOK)
        {
            moduleSize = parameters.Size;
            timestamp = parameters.TimeDateStamp;
            checksum = parameters.Checksum;
        }
        return hr;
    }

    public HResult GetModuleVersionInformation(int index, out VS_FIXEDFILEINFO fileInfo)
    {
        ThrowIfDisposed();
        int versionBufferSize = Marshal.SizeOf<VS_FIXEDFILEINFO>();
        byte[] versionBuffer = new byte[versionBufferSize];
        fileInfo = default;

        fixed (byte* itemPtr = s_getVersionInfo)
        fixed (byte* versionBufferPtr = versionBuffer)
        {
            HResult hr = _symbols.GetModuleVersionInformation((uint)index, 0, itemPtr, versionBufferPtr, (uint)versionBufferSize, null);
            if (hr == HResult.S_OK)
            {
                fileInfo = *(VS_FIXEDFILEINFO*)versionBufferPtr;
            }
            return hr;
        }
    }

    public HResult GetModuleVersionString(int index, out string version)
    {
        ThrowIfDisposed();
        byte[] versionBuffer = new byte[1024];
        version = null!;

        fixed (byte* itemPtr = s_getVersionString)
        fixed (byte* versionBufferPtr = versionBuffer)
        {
            int hr = _symbols.GetModuleVersionInformation((uint)index, 0, itemPtr, versionBufferPtr, (uint)versionBuffer.Length, null);
            if (hr == HResult.S_OK)
            {
                version = Marshal.PtrToStringAnsi(new IntPtr(versionBufferPtr))!;
            }
            return hr;
        }
    }

    public HResult GetNumberThreads(out uint number)
    {
        ThrowIfDisposed();
        return _system.GetNumberThreads(out number);
    }

    public HResult GetThreadIdsByIndex(uint start, uint count, uint[] ids, uint[] sysIds)
    {
        ThrowIfDisposed();
        if (ids is not null && (start >= ids.Length || start + count > ids.Length))
        {
            throw new ArgumentOutOfRangeException(nameof(ids));
        }

        if (sysIds is not null && (start >= sysIds.Length || start + count > sysIds.Length))
        {
            throw new ArgumentOutOfRangeException(nameof(sysIds));
        }

        fixed (uint* pids = ids)
        fixed (uint* psysIds = sysIds)
        {
            return _system.GetThreadIdsByIndex(start, count, pids, psysIds);
        }
    }

    public HResult GetThreadContext(uint threadId, uint contextFlags, byte[] context)
    {
        ThrowIfDisposed();
        HResult hr = SetCurrentThreadIdFromSystemId(threadId, out uint originalThreadId);
        if (!hr.IsOK)
        {
            return hr;
        }

        Array.Clear(context, 0, context.Length);
        fixed (byte* contextPtr = context)
        {
            SetContextFlags(contextPtr, context.Length, contextFlags);

            hr = _advanced.GetThreadContext(contextPtr, (uint)context.Length);

            // Cleanup: failure here doesn't change the GetThreadContext result.
            _system.SetCurrentThreadId(originalThreadId);

            SetContextFlags(contextPtr, context.Length, contextFlags);
        }
        return hr;
    }

    public HResult GetCurrentProcessId(out uint processId)
    {
        ThrowIfDisposed();
        return _system.GetCurrentProcessSystemId(out processId);
    }

    public HResult GetCurrentThreadId(out uint threadId)
    {
        ThrowIfDisposed();
        return _system.GetCurrentThreadSystemId(out threadId);
    }

    public HResult SetCurrentThreadId(uint threadId)
    {
        ThrowIfDisposed();
        HResult hr = _system.GetThreadIdBySystemId(threadId, out uint index);
        if (!hr.IsOK)
        {
            return hr;
        }
        return _system.SetCurrentThreadId(index);
    }

    public HResult GetThreadTeb(uint threadId, out ulong teb)
    {
        ThrowIfDisposed();
        teb = 0;
        HResult hr = SetCurrentThreadIdFromSystemId(threadId, out uint originalThreadId);
        if (!hr.IsOK)
        {
            return hr;
        }

        hr = _system.GetCurrentThreadTeb(out teb);
        _system.SetCurrentThreadId(originalThreadId);
        return hr;
    }

    public HResult VirtualUnwind(uint threadId, Span<byte> context)
    {
        ThrowIfDisposed();
        return HResult.E_NOTIMPL;
    }

    public HResult GetSymbolPath(out string symbolPath)
    {
        ThrowIfDisposed();
        symbolPath = null!;
        HResult hr = _symbols.GetSymbolPath(null, 0, out uint pathSize);
        if (hr == HResult.S_OK)
        {
            if (pathSize > 0)
            {
                byte[] buffer = new byte[pathSize];
                fixed (byte* bufferPtr = buffer)
                {
                    hr = _symbols.GetSymbolPath(bufferPtr, (uint)buffer.Length, out pathSize);
                    if (hr == HResult.S_OK)
                    {
                        symbolPath = Encoding.ASCII.GetString(bufferPtr, (int)pathSize - 1);
                    }
                }
            }
            else
            {
                hr = HResult.E_INVALIDARG;
            }
        }
        return hr;
    }

    public HResult GetSymbolByOffset(int moduleIndex, ulong address, out string symbol, out ulong displacement)
    {
        ThrowIfDisposed();
        symbol = null!;
        HResult hr = _symbols.GetNameByOffset(address, null, 0, out uint symbolSize, out displacement);
        if (hr == HResult.S_OK)
        {
            if (symbolSize > 0)
            {
                byte[] symbolBuffer = new byte[symbolSize];
                fixed (byte* symbolBufferPtr = symbolBuffer)
                {
                    hr = _symbols.GetNameByOffset(address, symbolBufferPtr, (uint)symbolBuffer.Length, out symbolSize, out displacement);
                    if (hr == HResult.S_OK)
                    {
                        symbol = Encoding.ASCII.GetString(symbolBufferPtr, (int)symbolSize - 1);
                        int bangIndex = symbol.IndexOf('!');
                        if (bangIndex != -1)
                        {
                            symbol = symbol.Remove(0, bangIndex + 1);
                        }
                    }
                }
            }
            else
            {
                hr = HResult.E_INVALIDARG;
            }
        }
        return hr;
    }

    public HResult GetOffsetBySymbol(int moduleIndex, string symbol, out ulong address)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(symbol);
        address = 0;

        byte[] moduleNameBuffer = new byte[256];
        string moduleName;
        while (true)
        {
            fixed (byte* moduleNamePtr = moduleNameBuffer)
            {
                uint moduleNameSize = 0;
                HResult hr = _symbols.GetModuleNames(
                    (uint)moduleIndex,
                    0,
                    null,
                    0,
                    null,
                    moduleNamePtr,
                    (uint)moduleNameBuffer.Length,
                    &moduleNameSize,
                    null,
                    0,
                    null);

                if (hr == HResult.S_FALSE && moduleNameSize > (uint)moduleNameBuffer.Length)
                {
                    moduleNameBuffer = new byte[moduleNameSize];
                    continue;
                }

                if (hr < HResult.S_OK)
                {
                    return hr;
                }

                if (moduleNameSize == 0)
                {
                    return HResult.E_INVALIDARG;
                }

                int length = Math.Min((int)moduleNameSize - 1, moduleNameBuffer.Length);
                moduleName = Encoding.ASCII.GetString(moduleNamePtr, length);
                break;
            }
        }

        byte[] symbolBytes = Encoding.ASCII.GetBytes($"{moduleName}!{symbol}\0");
        fixed (byte* symbolPtr = symbolBytes)
        {
            return _symbols.GetOffsetByName(symbolPtr, out address);
        }
    }

    public HResult GetTypeId(int moduleIndex, string typeName, out ulong typeId)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(typeName))
        {
            throw new ArgumentException(nameof(typeName));
        }

        typeId = 0;
        HResult hr = _symbols.GetModuleByIndex((uint)moduleIndex, out ulong moduleBase);
        if (!hr.IsOK)
        {
            return hr;
        }

        byte[] typeNameBytes = Encoding.ASCII.GetBytes(typeName + "\0");
        fixed (byte* typeNamePtr = typeNameBytes)
        {
            hr = _symbols.GetTypeId(moduleBase, typeNamePtr, out uint id);
            if (hr.IsOK)
            {
                typeId = id;
            }
            return hr;
        }
    }

    public HResult GetFieldOffset(int moduleIndex, ulong typeId, string typeName, string fieldName, out uint offset)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(fieldName))
        {
            throw new ArgumentException(nameof(fieldName));
        }

        offset = 0;
        HResult hr = _symbols.GetModuleByIndex((uint)moduleIndex, out ulong moduleBase);
        if (!hr.IsOK)
        {
            return hr;
        }

        byte[] fieldNameBytes = Encoding.ASCII.GetBytes(fieldName + "\0");
        fixed (byte* fieldNamePtr = fieldNameBytes)
        {
            return _symbols.GetFieldOffset(moduleBase, (uint)typeId, fieldNamePtr, out offset);
        }
    }

    public int GetOutputWidth()
    {
        ThrowIfDisposed();
        // IDebugClient::GetOutputWidth always returns 80 under WinDbg/CDB, so match native SOS and return int.MaxValue.
        return int.MaxValue;
    }

    public bool SupportsDml
    {
        get
        {
            ThrowIfDisposed();
            HResult hr = _control.GetEngineOptions(out DEBUG_ENGOPT options);
            return hr.IsOK && (options & DEBUG_ENGOPT.PREFER_DML) != 0;
        }
    }

    public void OutputDmlString(DEBUG_OUTPUT mask, string message)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(message);
        byte[] messageBytes = Encoding.ASCII.GetBytes(message + "\0");
        fixed (byte* formatPtr = s_percentS)
        fixed (byte* messagePtr = messageBytes)
        {
            byte* argPtr = messagePtr;
            _control.ControlledOutputVaList(DEBUG_OUTCTL.AMBIENT_DML, mask, formatPtr, (IntPtr)(&argPtr));
        }
    }

    public HResult AddModuleSymbol(string symbolFileName)
    {
        ThrowIfDisposed();
        return HResult.E_NOTIMPL;
    }

    public HResult GetLastException(out uint processId, out int threadId, out EXCEPTION_RECORD64 exceptionRecord)
    {
        ThrowIfDisposed();
        exceptionRecord = default;

        HResult hr = _control.GetLastEventInformation(out DEBUG_EVENT type, out uint procId, out uint tid, null, 0, null, null, 0, null);
        processId = procId;
        threadId = (int)tid;
        if (hr.IsOK && type != DEBUG_EVENT.EXCEPTION)
        {
            return HResult.E_FAIL;
        }

        DEBUG_LAST_EVENT_INFO_EXCEPTION exceptionInfo = default;
        hr = _control.GetLastEventInformation(
            out _,
            out procId,
            out tid,
            &exceptionInfo,
            (uint)Unsafe.SizeOf<DEBUG_LAST_EVENT_INFO_EXCEPTION>(),
            null,
            null,
            0,
            null);

        processId = procId;
        threadId = (int)tid;
        if (hr.IsOK)
        {
            exceptionRecord = exceptionInfo.ExceptionRecord;
        }
        Debug.Assert(hr != HResult.S_FALSE);
        return hr;
    }

    public void FlushCheck()
    {
        ThrowIfDisposed();

        // Create the target, or update it if the debugger's current process has changed.
        if (GetCurrentProcessId(out uint processId).IsOK)
        {
            _hostServices.UpdateTarget(processId);
        }

        // Has the target been continued since the last command?
        if (_flushNeeded)
        {
            _flushNeeded = false;
            _hostServices.FlushTarget();
        }
    }

    public IReadOnlyList<string> ExecuteHostCommand(string commandLine, DEBUG_OUTPUT interestMask = DEBUG_OUTPUT.NORMAL)
    {
        ThrowIfDisposed();
        CaptureConsoleService console = new();
        ExecuteHostCommand(commandLine, (DEBUG_OUTPUT mask, string text) =>
        {
            if ((mask & interestMask) != 0)
            {
                console.Write(text);
            }
        });
        return console.OutputLines;
    }

    public void ExecuteHostCommand(string commandLine, ExecuteHostCommandCallback outputCallback)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(commandLine);
        ArgumentNullException.ThrowIfNull(outputCallback);

        _client.GetOutputCallbacks(out IntPtr previousCallbacks);
        OutputCaptureCallbacks capture = new(outputCallback);
        IntPtr capturePtr = (IntPtr)ComInterfaceMarshaller<INativeDebugOutputCallbacks>.ConvertToUnmanaged(capture);
        try
        {
            _client.SetOutputCallbacks(capturePtr);
            byte[] commandBytes = Encoding.ASCII.GetBytes(commandLine + "\0");
            fixed (byte* commandPtr = commandBytes)
            {
                HResult hr = _control.Execute(DEBUG_OUTCTL.THIS_CLIENT, commandPtr, DEBUG_EXECUTE.NO_REPEAT);
                if (!hr.IsOK)
                {
                    throw new DiagnosticsException($"{commandLine} FAILED {hr}");
                }
            }
        }
        finally
        {
            _client.SetOutputCallbacks(previousCallbacks);
            if (previousCallbacks != IntPtr.Zero)
            {
                Marshal.Release(previousCallbacks);
            }
            Marshal.Release(capturePtr);
        }
    }

    internal void ExecuteSilent(string commandLine)
    {
        ThrowIfDisposed();
        byte[] commandBytes = Encoding.ASCII.GetBytes(commandLine + "\0");
        fixed (byte* commandPtr = commandBytes)
        {
            _control.Execute(DEBUG_OUTCTL.IGNORE, commandPtr, DEBUG_EXECUTE.NOT_LOGGED | DEBUG_EXECUTE.NO_REPEAT);
        }
    }

    public HResult GetDacSignatureVerificationSettings(out bool value)
    {
        ThrowIfDisposed();
        value = false;
        if (_settings is null)
        {
            return HResult.E_NOTIMPL;
        }

        INativeModelObject? category = null;
        INativeModelObject? setting = null;
        try
        {
            fixed (char* categoryKey = "EngineInitialization")
            {
                int hr = _settings.GetKeyValue(categoryKey, out IntPtr categoryPtr, null);
                if (hr < 0)
                {
                    return hr;
                }
                category = WrapUniqueAndRelease<INativeModelObject>(categoryPtr);
            }
            if (category is null)
            {
                return HResult.E_FAIL;
            }

            fixed (char* settingKey = "SecureLoadDotNetExtensions")
            {
                int hr = category.GetKeyValue(settingKey, out IntPtr settingPtr, null);
                if (hr < 0)
                {
                    return hr;
                }
                setting = WrapUniqueAndRelease<INativeModelObject>(settingPtr);
            }
            if (setting is null)
            {
                return HResult.E_FAIL;
            }

            int valueHr = setting.GetIntrinsicValue(out NativeVariant variant);
            if (valueHr < 0)
            {
                return valueHr;
            }
            try
            {
                if (variant.vt != NativeVariant.VT_BOOL)
                {
                    return HResult.E_INVALIDARG;
                }
                value = unchecked((short)variant.data1.ToInt64()) != 0;
                return HResult.S_OK;
            }
            finally
            {
                VariantClear(&variant);
            }
        }
        finally
        {
            ReleaseUnique(setting);
            ReleaseUnique(category);
        }
    }

    #endregion

    #region IRemoteMemoryService

    bool IRemoteMemoryService.AllocateMemory(ulong address, uint size, uint typeFlags, uint protectFlags, out ulong remoteAddress)
    {
        ThrowIfDisposed();
        remoteAddress = 0;
        if (_system.GetCurrentProcessHandle(out ulong processHandle) < 0)
        {
            return false;
        }
        IntPtr allocation = VirtualAllocEx((IntPtr)(nint)processHandle, (IntPtr)(nint)address, size, typeFlags, protectFlags);
        if (allocation == IntPtr.Zero)
        {
            return false;
        }
        remoteAddress = (ulong)(nuint)allocation;
        return true;
    }

    bool IRemoteMemoryService.FreeMemory(ulong address, uint size, uint typeFlags)
    {
        ThrowIfDisposed();
        if (_system.GetCurrentProcessHandle(out ulong processHandle) < 0)
        {
            return false;
        }
        return VirtualFreeEx((IntPtr)(nint)processHandle, (IntPtr)(nint)address, size, typeFlags);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint dwFreeType);

    [LibraryImport("oleaut32.dll")]
    private static partial int VariantClear(NativeVariant* pvarg);

    #endregion

    #region IThreadStackTraceService

    IStack IThreadStackTraceService.GetDebuggerStackTrace(uint threadId, int maxFrames)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(maxFrames);
        if (maxFrames == 0)
        {
            return new DbgEngStack(Array.Empty<DEBUG_STACK_FRAME>(), 0);
        }

        HResult hr = SetCurrentThreadIdFromSystemId(threadId, out uint originalThreadId);
        if (!hr.IsOK)
        {
            throw new DiagnosticsException($"Failed to get the debugger stack trace for thread {threadId:x8}: {hr}");
        }

        DEBUG_STACK_FRAME[] frames = new DEBUG_STACK_FRAME[maxFrames];
        uint framesFilled = 0;
        try
        {
            fixed (DEBUG_STACK_FRAME* framesPtr = frames)
            {
                hr = _control.GetStackTrace(0, 0, 0, framesPtr, (uint)frames.Length, &framesFilled);
            }
        }
        finally
        {
            _system.SetCurrentThreadId(originalThreadId);
        }

        if (!hr.IsOK)
        {
            throw new DiagnosticsException($"Failed to get the debugger stack trace for thread {threadId:x8}: {hr}");
        }
        if (framesFilled > frames.Length)
        {
            throw new DiagnosticsException(
                $"Debugger stack trace for thread {threadId:x8} returned {framesFilled} frames for a {frames.Length}-frame buffer.");
        }

        return new DbgEngStack(frames, (int)framesFilled);
    }

    private sealed class DbgEngStack : IStack
    {
        private readonly DEBUG_STACK_FRAME[] _frames;

        internal DbgEngStack(DEBUG_STACK_FRAME[] frames, int frameCount)
        {
            _frames = frames;
            FrameCount = frameCount;
        }

        public int FrameCount { get; }

        public IStackFrame GetStackFrame(int index)
        {
            if (index < 0 || index >= FrameCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return new DbgEngStackFrame(_frames[index]);
        }
    }

    private sealed class DbgEngStackFrame : IStackFrame
    {
        private readonly DEBUG_STACK_FRAME _frame;

        internal DbgEngStackFrame(DEBUG_STACK_FRAME frame) => _frame = frame;

        public ulong InstructionPointer => _frame.InstructionOffset;
        public ulong StackPointer => _frame.StackOffset;
        public ulong ModuleBase => throw new NotImplementedException();

        public void GetMethodName(out string moduleName, out string methodName, out ulong displacement)
        {
            throw new NotImplementedException();
        }
    }

    #endregion

    #region INativeDebuggerExpressionService

    int INativeDebuggerExpressionService.EvaluateExpression(string expression, out ulong value)
    {
        ThrowIfDisposed();
        value = 0;
        if (string.IsNullOrEmpty(expression))
        {
            return HResult.E_INVALIDARG;
        }

        byte[] expressionBytes = Encoding.ASCII.GetBytes(expression + "\0");
        fixed (byte* expressionPtr = expressionBytes)
        {
            int hr = _control.Evaluate(expressionPtr, DEBUG_VALUE_TYPE.INT64, out DEBUG_VALUE debugValue, out uint remainderIndex);
            if (hr < 0)
            {
                return hr;
            }
            if (remainderIndex >= expressionBytes.Length || expressionBytes[remainderIndex] != 0)
            {
                return HResult.E_INVALIDARG;
            }
            value = debugValue.I64;
            return HResult.S_OK;
        }
    }

    #endregion

    #region INativeDebuggerDumpService

    int INativeDebuggerDumpService.IsMinidumpSafeModeEnabled()
    {
        ThrowIfDisposed();
        return _hostServices.MinidumpSafeModeEnabled ? ((INativeDebuggerDumpService)this).IsMinidump() : HResult.S_FALSE;
    }

    int INativeDebuggerDumpService.IsMinidump()
    {
        ThrowIfDisposed();
        int hr = _control.GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier);
        if (hr < 0)
        {
            return hr;
        }
        if (debugClass == DEBUG_CLASS.USER_WINDOWS && qualifier == DEBUG_CLASS_QUALIFIER.USER_WINDOWS_SMALL_DUMP)
        {
            hr = _control.GetDumpFormatFlags(out DEBUG_FORMAT formatFlags);
            if (hr < 0)
            {
                return hr;
            }
            if ((formatFlags & DEBUG_FORMAT.USER_SMALL_FULL_MEMORY) == 0)
            {
                return HResult.S_OK;
            }
        }
        return HResult.S_FALSE;
    }

    int INativeDebuggerDumpService.IsKernelMode()
    {
        ThrowIfDisposed();
        int hr = _control.GetDebuggeeType(out DEBUG_CLASS debugClass, out _);
        if (hr < 0)
        {
            return hr;
        }
        return debugClass == DEBUG_CLASS.KERNEL ? HResult.S_OK : HResult.S_FALSE;
    }

    #endregion

    #region Helpers

    private HResult SetCurrentThreadIdFromSystemId(uint sysId, out uint originalThreadId)
    {
        HResult hr = _system.GetCurrentThreadId(out originalThreadId);
        if (!hr.IsOK)
        {
            return hr;
        }
        hr = _system.GetThreadIdBySystemId(sysId, out uint requestedThreadId);
        if (!hr.IsOK)
        {
            return hr;
        }
        return _system.SetCurrentThreadId(requestedThreadId);
    }

    private void SetContextFlags(byte* context, int contextSize, uint contextFlags)
    {
        int offset = 0;
        if (_control.GetExecutingProcessorType(out IMAGE_FILE_MACHINE processorType) >= 0 &&
            (processorType == IMAGE_FILE_MACHINE.AMD64 || processorType == IMAGE_FILE_MACHINE.ARM64EC))
        {
            // AMD64_CONTEXT.ContextFlags is at offset 0x30 (after P1Home..P6Home).
            offset = 0x30;
        }
        if (offset + sizeof(uint) <= contextSize)
        {
            *(uint*)(context + offset) = contextFlags;
        }
    }

    private static bool IsRuntimeModuleName(string moduleName)
    {
        return moduleName.Equals("clr", StringComparison.OrdinalIgnoreCase) ||
            moduleName.Equals("coreclr", StringComparison.OrdinalIgnoreCase) ||
            moduleName.Equals("libcoreclr.so", StringComparison.OrdinalIgnoreCase) ||
            moduleName.Equals("libcoreclr.dylib", StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region COM Callbacks

    [GeneratedComClass]
    private sealed partial class EventCallbacks : INativeDebugEventCallbacks
    {
        private readonly DbgEngDebuggerServices _owner;

        internal EventCallbacks(DbgEngDebuggerServices owner) => _owner = owner;

        public int GetInterestMask(out DEBUG_EVENT mask)
        {
            mask = DEBUG_EVENT.CREATE_PROCESS |
                DEBUG_EVENT.EXIT_PROCESS |
                DEBUG_EVENT.LOAD_MODULE |
                DEBUG_EVENT.CHANGE_ENGINE_STATE |
                DEBUG_EVENT.CHANGE_SYMBOL_STATE;
            return HResult.S_OK;
        }

        public int Breakpoint(IntPtr breakpoint) => (int)DEBUG_STATUS_NO_CHANGE;

        public int Exception(EXCEPTION_RECORD64* record, uint firstChance) => (int)DEBUG_STATUS_NO_CHANGE;

        public int CreateThread(ulong handle, ulong dataOffset, ulong startOffset) => (int)DEBUG_STATUS_NO_CHANGE;

        public int ExitThread(uint exitCode) => (int)DEBUG_STATUS_NO_CHANGE;

        public int CreateProcess(
            ulong imageFileHandle,
            ulong handle,
            ulong baseOffset,
            uint moduleSize,
            byte* moduleName,
            byte* imageName,
            uint checksum,
            uint timeDateStamp,
            ulong initialThreadHandle,
            ulong threadDataOffset,
            ulong startOffset)
        {
            _owner._hostServices.CreateTarget();
            return (int)DEBUG_STATUS_NO_CHANGE;
        }

        public int ExitProcess(uint exitCode)
        {
            _owner._hostServices.DestroyTarget();
            return (int)DEBUG_STATUS_NO_CHANGE;
        }

        public int LoadModule(
            ulong imageFileHandle,
            ulong baseOffset,
            uint moduleSize,
            byte* moduleName,
            byte* imageName,
            uint checksum,
            uint timeDateStamp)
        {
            if (moduleName is not null)
            {
                string? name = Marshal.PtrToStringAnsi((IntPtr)moduleName);
                if (name is not null && IsRuntimeModuleName(name))
                {
                    _owner._hostServices.FlushTarget();
                }
            }
            return (int)DEBUG_STATUS_NO_CHANGE;
        }

        public int UnloadModule(byte* imageBaseName, ulong baseOffset) => (int)DEBUG_STATUS_NO_CHANGE;

        public int SystemError(uint error, uint level) => (int)DEBUG_STATUS_NO_CHANGE;

        public int SessionStatus(DEBUG_SESSION status) => (int)DEBUG_STATUS_NO_CHANGE;

        public int ChangeDebuggeeState(DEBUG_CDS flags, ulong argument) => (int)DEBUG_STATUS_NO_CHANGE;

        public int ChangeEngineState(DEBUG_CES flags, ulong argument)
        {
            if (flags == DEBUG_CES.EXECUTION_STATUS && (argument & DEBUG_STATUS_MASK) == (ulong)DEBUG_STATUS.BREAK)
            {
                _owner._flushNeeded = true;
            }
            return (int)DEBUG_STATUS_NO_CHANGE;
        }

        public int ChangeSymbolState(DEBUG_CSS flags, ulong argument)
        {
            if (flags == DEBUG_CSS.PATHS)
            {
                _owner._hostServices.RefreshSymbolPath();
            }
            return (int)DEBUG_STATUS_NO_CHANGE;
        }
    }

    [GeneratedComClass]
    private sealed partial class OutputCaptureCallbacks : INativeDebugOutputCallbacks
    {
        private readonly ExecuteHostCommandCallback _callback;

        internal OutputCaptureCallbacks(ExecuteHostCommandCallback callback) => _callback = callback;

        public int Output(DEBUG_OUTPUT mask, byte* text)
        {
            if (text is not null)
            {
                string? message = Marshal.PtrToStringAnsi((IntPtr)text);
                if (message is not null)
                {
                    _callback(mask, message);
                }
            }
            return HResult.S_OK;
        }
    }

    #endregion
}
