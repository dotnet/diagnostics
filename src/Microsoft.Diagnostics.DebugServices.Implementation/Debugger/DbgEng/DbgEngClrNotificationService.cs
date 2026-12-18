// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using DacExceptionRecord = Microsoft.Diagnostics.DataContractReader.Legacy.EXCEPTION_RECORD64;
using DbgEngExceptionRecord = Microsoft.Diagnostics.DebugServices.Interop.DbgEng.EXCEPTION_RECORD64;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

internal sealed partial class DbgEngClrNotificationService(
    INativeDebugClient debugger,
    INativeDebugControl control,
    IContextService context) : ClrNotificationServiceBase(context)
{
    private const uint ClrDbgNotificationException = 0x04242420;
    private static ReadOnlySpan<byte> ContinueCommand => "gh\0"u8;

    private DEBUG_EXCEPTION_FILTER_PARAMETERS _originalFilter;
    private uint _filterIndex;
    private INativeDebugClient? _client;
    private ExceptionCallbacks? _callbacks;
    private bool _filterChanged;
    private bool _commandChanged;

    protected override unsafe void Start()
    {
        DEBUG_EXCEPTION_FILTER_PARAMETERS original = GetFilter(out uint filterIndex);
        RegisterNativeCallback();
        _originalFilter = original;
        _filterIndex = filterIndex;
        if (original.ExecutionOption != DEBUG_FILTER_EXEC_OPTION.BREAK)
        {
            DEBUG_EXCEPTION_FILTER_PARAMETERS filter = original;
            filter.ExecutionOption = DEBUG_FILTER_EXEC_OPTION.BREAK;
            int hr = control.SetExceptionFilterParameters(1, &filter);
            if (hr < 0)
            {
                throw new DiagnosticsException($"Unable to enable the CLRN exception filter: {hr:X8}");
            }
            _filterChanged = true;
        }

        fixed (byte* command = ContinueCommand)
        {
            int hr = control.SetEventFilterCommand(filterIndex, command);
            if (hr < 0)
            {
                throw new DiagnosticsException($"Unable to configure the CLRN exception filter command: {hr:X8}");
            }
            _commandChanged = true;
        }
    }

    protected override void Stop()
    {
        RestoreFilter();
        ClearNativeCallback();
    }

    protected override void StartWaitingForRuntime() => RegisterNativeCallback();

    protected override void StopWaitingForRuntime() => ClearNativeCallback();

    private void ClearNativeCallback()
    {
        INativeDebugClient? client = Interlocked.Exchange(ref _client, null);
        if (client is null)
        {
            return;
        }
        ExceptionCallbacks? callbacks = _callbacks;
        try
        {
            int hr = client.SetEventCallbacks(null);
            if (hr < 0)
            {
                Trace.TraceError($"Unable to unregister debugger event callbacks: {hr:X8}");
            }
        }
        finally
        {
            _callbacks = null;
            ReleaseClient(client);
            GC.KeepAlive(callbacks);
        }
    }

    private unsafe void RegisterNativeCallback()
    {
        if (_client is not null)
        {
            return;
        }

        int hr = debugger.CreateClient(out IntPtr clientPointer);
        if (hr < 0 || clientPointer == IntPtr.Zero)
        {
            if (clientPointer != IntPtr.Zero)
            {
                Marshal.Release(clientPointer);
            }
            throw new DiagnosticsException($"Unable to create a debugger client: {hr:X8}");
        }

        INativeDebugClient client;
        try
        {
            client = UniqueComInterfaceMarshaller<INativeDebugClient>.ConvertToManaged((void*)clientPointer)
                ?? throw new DiagnosticsException("Unable to marshal the debugger client.");
        }
        finally
        {
            Marshal.Release(clientPointer);
        }

        ExceptionCallbacks callbacks = new(this);
        try
        {
            hr = client.SetEventCallbacks(callbacks);
        }
        catch
        {
            ReleaseClient(client);
            throw;
        }
        if (hr < 0)
        {
            ReleaseClient(client);
            throw new DiagnosticsException($"Unable to register debugger event callbacks: {hr:X8}");
        }
        _callbacks = callbacks;
        _client = client;
    }

    private static void ReleaseClient(INativeDebugClient client)
    {
        if ((object)client is not ComObject proxy)
        {
            throw new DiagnosticsException("The debugger client is not a COM proxy.");
        }
        ComWrapper.FinalReleaseUniqueProxy(proxy);
    }

    private unsafe DEBUG_EXCEPTION_FILTER_PARAMETERS GetFilter(out uint filterIndex)
    {
        int hr = control.GetNumberEventFilters(out uint specificEvents, out uint specificExceptions, out uint arbitraryExceptions);
        if (hr < 0)
        {
            throw new DiagnosticsException($"Unable to query debugger event filters: {hr:X8}");
        }

        uint totalExceptions = checked(specificExceptions + arbitraryExceptions);
        if (totalExceptions == 0)
        {
            throw new DiagnosticsException("Unable to locate the CLRN exception filter.");
        }

        DEBUG_EXCEPTION_FILTER_PARAMETERS[] filters = new DEBUG_EXCEPTION_FILTER_PARAMETERS[totalExceptions];
        fixed (DEBUG_EXCEPTION_FILTER_PARAMETERS* ptr = filters)
        {
            hr = control.GetExceptionFilterParameters(totalExceptions, null, specificEvents, ptr);
            if (hr < 0)
            {
                throw new DiagnosticsException($"Unable to read debugger exception filters: {hr:X8}");
            }
        }

        for (int i = 0; i < filters.Length; i++)
        {
            if (filters[i].ExceptionCode == ClrNotificationException)
            {
                DEBUG_EXCEPTION_FILTER_PARAMETERS filter = filters[i];
                if (filter.CommandSize > 1 || filter.SecondCommandSize > 1)
                {
                    throw new DiagnosticsException("The CLRN filter already runs a debugger command. Remove that command before enabling managed decoding.");
                }
                filterIndex = specificEvents + (uint)i;
                return filter;
            }
        }

        throw new DiagnosticsException("Unable to locate the CLRN exception filter.");
    }

    private unsafe void RestoreFilter()
    {
        if (_commandChanged)
        {
            Span<byte> commandBuffer = stackalloc byte[ContinueCommand.Length + 1];
            fixed (byte* buffer = commandBuffer)
            {
                int hr = control.GetEventFilterCommand(_filterIndex, buffer, commandBuffer.Length, out uint commandSize);
                if (hr >= 0 && commandSize == (uint)ContinueCommand.Length && commandBuffer.Slice(0, ContinueCommand.Length).SequenceEqual(ContinueCommand))
                {
                    byte empty = 0;
                    hr = control.SetEventFilterCommand(_filterIndex, &empty);
                    if (hr < 0)
                    {
                        throw new DiagnosticsException($"Unable to clear the CLRN exception filter command: {hr:X8}");
                    }
                }
            }
            _commandChanged = false;
        }

        if (!_filterChanged)
        {
            return;
        }
        uint exceptionCode = ClrNotificationException;
        DEBUG_EXCEPTION_FILTER_PARAMETERS current;
        int status = control.GetExceptionFilterParameters(1, &exceptionCode, 0, &current);
        if (status < 0)
        {
            throw new DiagnosticsException($"Unable to read the CLRN exception filter for restoration: {status:X8}");
        }
        if (current.ExecutionOption == DEBUG_FILTER_EXEC_OPTION.BREAK)
        {
            current.ExecutionOption = _originalFilter.ExecutionOption;
            status = control.SetExceptionFilterParameters(1, &current);
            if (status < 0)
            {
                throw new DiagnosticsException($"Unable to restore the CLRN exception filter: {status:X8}");
            }
        }
        _filterChanged = false;
    }

    private unsafe DEBUG_STATUS HandleException(DbgEngExceptionRecord record, bool firstChance)
    {
        if (firstChance && record.ExceptionCode == ClrDbgNotificationException && IsWaitingForRuntime)
        {
            return HandleRuntimeLoaded() ? DEBUG_STATUS.BREAK : DEBUG_STATUS.NO_CHANGE;
        }

        if (!firstChance || record.ExceptionCode != ClrNotificationException || !HasHandlers)
        {
            return DEBUG_STATUS.NO_CHANGE;
        }

        IXCLRDataProcess process = GetCurrentClrDataProcess();
        int flushHr = process.Flush();
        if (flushHr < 0)
        {
            throw new DiagnosticsException($"Unable to flush the CLR data process: {flushHr:X8}");
        }
        DacExceptionRecord notification;
        if (process is ISOSDacInterface4 dac)
        {
            ClrDataAddress[] arguments = new ClrDataAddress[3];
            int needed = 0;
            int hr = dac.GetClrNotification(arguments, arguments.Length, &needed);
            if (hr < 0 || needed > arguments.Length)
            {
                throw new DiagnosticsException($"Unable to read CLR notification arguments: {hr:X8}, needed {needed}");
            }
            notification = CreateNotificationRecord(arguments);
        }
        else
        {
            // The .NET Framework DAC lacks ISOSDacInterface4; DbgEng supplies the exception record instead.
            notification = new DacExceptionRecord
            {
                ExceptionCode = record.ExceptionCode,
                ExceptionFlags = record.ExceptionFlags,
                ExceptionRecord = record.ExceptionRecord,
                ExceptionAddress = record.ExceptionAddress,
                NumberParameters = record.NumberParameters
            };
            for (int i = 0; i < DacExceptionRecord.ExceptionMaximumParameters; i++)
            {
                notification.ExceptionInformation[i] = record.ExceptionInformation[i];
            }
        }
        bool shouldStop = DispatchNotification(process, notification);
        return shouldStop ? DEBUG_STATUS.BREAK : DEBUG_STATUS.GO_HANDLED;
    }

    private DEBUG_STATUS HandleLoadModule(string? moduleName)
    {
        if (!IsWaitingForRuntime || !IsRuntimeModuleName(moduleName))
        {
            return DEBUG_STATUS.NO_CHANGE;
        }

        bool shouldStop = HandleRuntimeLoaded();
        return shouldStop ? DEBUG_STATUS.BREAK : DEBUG_STATUS.NO_CHANGE;
    }

    private static bool IsRuntimeModuleName(string? moduleName)
    {
        if (string.IsNullOrEmpty(moduleName))
        {
            return false;
        }
        return moduleName.Equals("clr", StringComparison.OrdinalIgnoreCase)
            || moduleName.Equals("coreclr", StringComparison.OrdinalIgnoreCase)
            || moduleName.Equals("libcoreclr", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedComClass]
    private sealed partial class ExceptionCallbacks(DbgEngClrNotificationService owner) : INativeDebugEventCallbacks
    {
        public int GetInterestMask(out DEBUG_EVENT mask)
        {
            mask = DEBUG_EVENT.EXCEPTION | DEBUG_EVENT.LOAD_MODULE;
            return 0;
        }

        public unsafe int Exception(DbgEngExceptionRecord* record, uint firstChance)
        {
            try
            {
                if (record is null)
                {
                    throw new DiagnosticsException("The debugger returned an invalid exception record.");
                }
                return (int)owner.HandleException(*record, firstChance != 0);
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return (int)DEBUG_STATUS.BREAK;
            }
        }

        public int Breakpoint(IntPtr breakpoint) => (int)DEBUG_STATUS.NO_CHANGE;
        public int CreateThread(ulong handle, ulong dataOffset, ulong startOffset) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ExitThread(uint exitCode) => (int)DEBUG_STATUS.NO_CHANGE;
        public unsafe int CreateProcess(ulong imageFileHandle, ulong handle, ulong baseOffset, uint moduleSize, byte* moduleName, byte* imageName, uint checksum, uint timeDateStamp, ulong initialThreadHandle, ulong threadDataOffset, ulong startOffset) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ExitProcess(uint exitCode) => (int)DEBUG_STATUS.NO_CHANGE;
        public unsafe int LoadModule(ulong imageFileHandle, ulong baseOffset, uint moduleSize, byte* moduleName, byte* imageName, uint checksum, uint timeDateStamp)
        {
            try
            {
                if (moduleName is null)
                {
                    return (int)DEBUG_STATUS.NO_CHANGE;
                }
                return (int)owner.HandleLoadModule(Marshal.PtrToStringUTF8((IntPtr)moduleName));
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return (int)DEBUG_STATUS.BREAK;
            }
        }
        public unsafe int UnloadModule(byte* imageBaseName, ulong baseOffset) => (int)DEBUG_STATUS.NO_CHANGE;
        public int SystemError(uint error, uint level) => (int)DEBUG_STATUS.NO_CHANGE;
        public int SessionStatus(DEBUG_SESSION status) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ChangeDebuggeeState(DEBUG_CDS flags, ulong argument) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ChangeEngineState(DEBUG_CES flags, ulong argument) => (int)DEBUG_STATUS.NO_CHANGE;
        public int ChangeSymbolState(DEBUG_CSS flags, ulong argument) => (int)DEBUG_STATUS.NO_CHANGE;
    }
}
