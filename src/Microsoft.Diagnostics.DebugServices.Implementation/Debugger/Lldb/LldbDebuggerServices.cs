// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using System.Threading;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Managed wrapper around the native <see cref="INativeLldbServices"/> COM interface implemented by <c>libsosplugin</c>.
/// </summary>
internal sealed unsafe class LldbDebuggerServices : IDebuggerServices, IThreadStackTraceService, INativeDebuggerExpressionService
{
    private static readonly byte[] s_getVersionInfo = Encoding.ASCII.GetBytes("\\\0");
    private static readonly byte[] s_getVersionString = Encoding.ASCII.GetBytes("\\StringFileInfo\\040904B0\\FileVersion\0");

    private readonly INativeLldbServices _native;
    private int _disposed;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    /// <summary>
    /// The native symbol interface if the host is DbgEng (always null for LLDB).
    /// </summary>
    public INativeDebugSymbols3? DebugSymbols
    {
        get
        {
            ThrowIfDisposed();
            return null;
        }
    }

    public INativeDebugAdvanced2? DebugAdvanced
    {
        get
        {
            ThrowIfDisposed();
            return null;
        }
    }

    internal LldbDebuggerServices(INativeLldbServices native)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && (object)_native is ComObject proxy)
        {
            ComWrapper.FinalReleaseUniqueProxy(proxy);
        }
    }

    public HResult GetOperatingSystem(out DebuggerOperatingSystem operatingSystem)
    {
        ThrowIfDisposed();
        HResult hr = _native.GetOperatingSystem(out int os);
        operatingSystem = (DebuggerOperatingSystem)os;
        return hr;
    }

    public HResult GetDebuggeeType(out DEBUG_CLASS debugClass, out DEBUG_CLASS_QUALIFIER qualifier)
    {
        ThrowIfDisposed();
        return _native.GetDebuggeeType(out debugClass, out qualifier);
    }

    public HResult GetProcessorType(out IMAGE_FILE_MACHINE type)
    {
        ThrowIfDisposed();
        return _native.GetProcessorType(out type);
    }

    public HResult AddCommand(string command, string help, IEnumerable<string> aliases)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(command) || string.IsNullOrEmpty(help) || aliases is null)
        {
            throw new ArgumentNullException();
        }

        byte[] commandBytes = Encoding.ASCII.GetBytes(command + "\0");
        byte[] helpBytes = Encoding.ASCII.GetBytes(help + "\0");
        IntPtr[] aliasHandles = aliases.Select((alias) => Marshal.StringToHGlobalAnsi(alias)).ToArray();
        try
        {
            fixed (byte* commandPtr = commandBytes)
            fixed (byte* helpPtr = helpBytes)
            fixed (IntPtr* aliasesPtr = aliasHandles)
            {
                return _native.AddCommand(commandPtr, helpPtr, aliasesPtr, aliasHandles.Length);
            }
        }
        finally
        {
            foreach (IntPtr handle in aliasHandles)
            {
                Marshal.FreeHGlobal(handle);
            }
        }
    }

    public void OutputString(DEBUG_OUTPUT mask, string message)
    {
        ThrowIfDisposed();
        if (message is null)
        {
            throw new ArgumentNullException(nameof(message));
        }

        byte[] messageBytes = Encoding.ASCII.GetBytes(message + "\0");
        fixed (byte* messagePtr = messageBytes)
        {
            _native.OutputString(mask, messagePtr);
        }
    }

    public HResult ReadVirtual(ulong offset, Span<byte> buffer, out int bytesRead)
    {
        ThrowIfDisposed();
        fixed (byte* bufferPtr = buffer)
        {
            return _native.ReadVirtual(offset, bufferPtr, (uint)buffer.Length, out bytesRead);
        }
    }

    public HResult WriteVirtual(ulong offset, Span<byte> buffer, out int bytesWritten)
    {
        ThrowIfDisposed();
        fixed (byte* bufferPtr = buffer)
        {
            return _native.WriteVirtual(offset, bufferPtr, (uint)buffer.Length, out bytesWritten);
        }
    }

    public HResult GetNumberModules(out uint loaded, out uint unloaded)
    {
        ThrowIfDisposed();
        return _native.GetNumberModules(out loaded, out unloaded);
    }

    public HResult GetModuleName(int index, out string imageName)
    {
        ThrowIfDisposed();
        imageName = null!;

        // GetModuleNames under lldb doesn't support querying just the
        // path length (imageNameBufferPtr = null) so use a fix size
        // image name buffer.
        byte[] imageNameBuffer = new byte[1024];
        fixed (byte* imageNameBufferPtr = imageNameBuffer)
        {
            HResult hr = _native.GetModuleNames(
                (uint)index,
                0,
                imageNameBufferPtr,
                (uint)imageNameBuffer.Length,
                out uint imageNameSize,
                null,
                0,
                null,
                null,
                0,
                null);

            if (hr >= HResult.S_OK)
            {
                if (imageNameSize > 0)
                {
                    imageName = Encoding.ASCII.GetString(imageNameBufferPtr, (int)imageNameSize - 1);
                }
                else
                {
                    hr = HResult.E_INVALIDARG;
                }
            }
            return hr;
        }
    }

    public HResult GetModuleInfo(int index, out ulong moduleBase, out ulong moduleSize, out uint timestamp, out uint checksum)
    {
        ThrowIfDisposed();
        return _native.GetModuleInfo((uint)index, out moduleBase, out moduleSize, out timestamp, out checksum);
    }

    public HResult GetModuleVersionInformation(int index, out VS_FIXEDFILEINFO fileInfo)
    {
        ThrowIfDisposed();
        int versionBufferSize = Marshal.SizeOf<VS_FIXEDFILEINFO>();
        byte[] versionBuffer = new byte[versionBufferSize];
        fileInfo = default;

        fixed (byte* getVersionInfoPtr = s_getVersionInfo)
        fixed (byte* versionBufferPtr = versionBuffer)
        {
            HResult hr = _native.GetModuleVersionInformation((uint)index, 0, getVersionInfoPtr, versionBufferPtr, (uint)versionBufferSize, null);
            if (hr == HResult.S_OK)
            {
                fileInfo = *((VS_FIXEDFILEINFO*)versionBufferPtr);
            }
            return hr;
        }
    }

    public HResult GetModuleVersionString(int index, out string version)
    {
        ThrowIfDisposed();
        byte[] versionBuffer = new byte[1024];
        version = null!;

        fixed (byte* getVersionStringPtr = s_getVersionString)
        fixed (byte* versionBufferPtr = versionBuffer)
        {
            int hr = _native.GetModuleVersionInformation((uint)index, 0, getVersionStringPtr, versionBufferPtr, (uint)versionBuffer.Length, null);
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
        return _native.GetNumberThreads(out number);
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
            return _native.GetThreadIdsByIndex(start, count, pids, psysIds);
        }
    }

    public HResult GetThreadContext(uint threadId, uint contextFlags, byte[] context)
    {
        ThrowIfDisposed();
        fixed (byte* contextPtr = context)
        {
            return _native.GetThreadContextBySystemId(threadId, contextFlags, (uint)context.Length, contextPtr);
        }
    }

    public HResult GetCurrentProcessId(out uint processId)
    {
        ThrowIfDisposed();
        return _native.GetCurrentProcessSystemId(out processId);
    }

    public HResult GetCurrentThreadId(out uint threadId)
    {
        ThrowIfDisposed();
        return _native.GetCurrentThreadSystemId(out threadId);
    }

    public HResult SetCurrentThreadId(uint threadId)
    {
        ThrowIfDisposed();
        return _native.SetCurrentThreadSystemId(threadId);
    }

    public HResult GetThreadTeb(uint threadId, out ulong teb)
    {
        ThrowIfDisposed();
        // The native code may not zero out this return pointer
#pragma warning disable IDE0059 // Unnecessary assignment of a value
        teb = 0;
#pragma warning restore IDE0059 // Unnecessary assignment of a value
        return _native.GetThreadTeb(threadId, out teb);
    }

    public HResult VirtualUnwind(uint threadId, Span<byte> context)
    {
        ThrowIfDisposed();
        fixed (byte* contextPtr = context)
        {
            return _native.VirtualUnwind(threadId, context.Length, contextPtr);
        }
    }

    public HResult GetSymbolPath(out string symbolPath)
    {
        ThrowIfDisposed();
        symbolPath = null!;

        // Get the path length first
        HResult hr = _native.GetSymbolPath(null, 0, out uint pathSize);
        if (hr == HResult.S_OK)
        {
            if (pathSize > 0)
            {
                // Now get the symbol path
                byte[] buffer = new byte[pathSize];
                fixed (byte* bufferPtr = buffer)
                {
                    hr = _native.GetSymbolPath(bufferPtr, (uint)buffer.Length, out pathSize);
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

        // Get the symbol length first
        HResult hr = _native.GetSymbolByOffset(moduleIndex, address, null, 0, out uint symbolSize, out displacement);
        if (hr == HResult.S_OK)
        {
            if (symbolSize > 0)
            {
                // Now get the symbol
                byte[] symbolBuffer = new byte[symbolSize];
                fixed (byte* symbolBufferPtr = symbolBuffer)
                {
                    hr = _native.GetSymbolByOffset(moduleIndex, address, symbolBufferPtr, symbolBuffer.Length, out symbolSize, out displacement);
                    if (hr == HResult.S_OK)
                    {
                        symbol = Encoding.ASCII.GetString(symbolBufferPtr, (int)symbolSize - 1);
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
        if (symbol is null)
        {
            throw new ArgumentNullException(nameof(symbol));
        }

        byte[] symbolBytes = Encoding.ASCII.GetBytes(symbol + "\0");
        fixed (byte* symbolPtr = symbolBytes)
        {
            return _native.GetOffsetBySymbol(moduleIndex, symbolPtr, out address);
        }
    }

    public HResult GetTypeId(int moduleIndex, string typeName, out ulong typeId)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(typeName))
        {
            throw new ArgumentException(nameof(typeName));
        }

        byte[] typeNameBytes = Encoding.ASCII.GetBytes(typeName + "\0");
        fixed (byte* typeNamePtr = typeNameBytes)
        {
            return _native.GetTypeId(moduleIndex, typeNamePtr, out typeId);
        }
    }

    public HResult GetFieldOffset(int moduleIndex, ulong typeId, string typeName, string fieldName, out uint offset)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(fieldName))
        {
            throw new ArgumentException(nameof(fieldName));
        }

        byte[] typeNameBytes = Encoding.ASCII.GetBytes(typeName + "\0");
        byte[] fieldNameBytes = Encoding.ASCII.GetBytes(fieldName + "\0");
        fixed (byte* typeNamePtr = typeNameBytes)
        fixed (byte* fieldNamePtr = fieldNameBytes)
        {
            return _native.GetFieldOffset(moduleIndex, typeNamePtr, typeId, fieldNamePtr, out offset);
        }
    }

    public int GetOutputWidth()
    {
        ThrowIfDisposed();
        return (int)_native.GetOutputWidth();
    }

    public bool SupportsDml
    {
        get
        {
            ThrowIfDisposed();
            uint supported = 0;
            _native.SupportsDml(&supported);
            return supported != 0;
        }
    }

    public void OutputDmlString(DEBUG_OUTPUT mask, string message)
    {
        ThrowIfDisposed();
        if (message is null)
        {
            throw new ArgumentNullException(nameof(message));
        }

        byte[] messageBytes = Encoding.ASCII.GetBytes(message + "\0");
        fixed (byte* messagePtr = messageBytes)
        {
            _native.OutputDmlString(mask, messagePtr);
        }
    }

    public HResult AddModuleSymbol(string symbolFileName)
    {
        ThrowIfDisposed();
        if (symbolFileName is null)
        {
            throw new ArgumentNullException(nameof(symbolFileName));
        }

        byte[] symbolFileNameBytes = Encoding.ASCII.GetBytes(symbolFileName + "\0");
        fixed (byte* ptr = symbolFileNameBytes)
        {
            return _native.AddModuleSymbol(IntPtr.Zero, ptr);
        }
    }

    public HResult GetLastException(out uint processId, out int threadId, out EXCEPTION_RECORD64 exceptionRecord)
    {
        ThrowIfDisposed();
        exceptionRecord = default;

        HResult hr = _native.GetLastEventInformation(out uint type, out processId, out threadId, null, 0, null, null, 0, null);
        if (hr.IsOK && type != (uint)DEBUG_EVENT.EXCEPTION)
        {
            return HResult.E_FAIL;
        }

        DEBUG_LAST_EVENT_INFO_EXCEPTION exceptionInfo;
        hr = _native.GetLastEventInformation(
            out _,
            out processId,
            out threadId,
            &exceptionInfo,
            Unsafe.SizeOf<DEBUG_LAST_EVENT_INFO_EXCEPTION>(),
            null,
            null,
            0,
            null);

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
        _native.FlushCheck();
    }

    public IReadOnlyList<string> ExecuteHostCommand(string commandLine, DEBUG_OUTPUT interestMask = DEBUG_OUTPUT.NORMAL)
    {
        ThrowIfDisposed();
        CaptureConsoleService console = new();
        ExecuteHostCommand(commandLine, (DEBUG_OUTPUT mask, string text) => {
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
        IntPtr callbackPtr = Marshal.GetFunctionPointerForDelegate(outputCallback);
        byte[] commandLineBytes = Encoding.ASCII.GetBytes(commandLine + "\0");
        fixed (byte* ptr = commandLineBytes)
        {
            HResult hr = _native.ExecuteHostCommand(ptr, callbackPtr);
            if (!hr.IsOK)
            {
                throw new DiagnosticsException($"{commandLine} FAILED {hr}");
            }
        }
    }

    public HResult GetDacSignatureVerificationSettings(out bool value)
    {
        ThrowIfDisposed();
        value = false;
        int dacSignatureVerificationEnabled = 0;
        HResult hr = _native.GetDacSignatureVerificationSettings(&dacSignatureVerificationEnabled);
        if (!hr.IsOK)
        {
            return hr;
        }
        value = dacSignatureVerificationEnabled != 0;
        return HResult.S_OK;
    }

    int INativeDebuggerExpressionService.EvaluateExpression(string expression, out ulong value)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(expression))
        {
            value = 0;
            return HResult.E_INVALIDARG;
        }

        byte[] expressionBytes = Encoding.UTF8.GetBytes(expression + "\0");
        fixed (byte* ptr = expressionBytes)
        {
            return _native.EvaluateExpression(ptr, out value);
        }
    }

    IStack IThreadStackTraceService.GetDebuggerStackTrace(uint threadId, int maxFrames)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(maxFrames);
        if (maxFrames == 0)
        {
            return new Stack(Array.Empty<DebuggerStackFrame>(), 0);
        }

        DebuggerStackFrame[] debuggerFrames = new DebuggerStackFrame[maxFrames];
        HResult result;
        uint framesFilled;
        fixed (DebuggerStackFrame* framesPtr = debuggerFrames)
        {
            result = _native.GetDebuggerStackTrace(threadId, framesPtr, debuggerFrames.Length, out framesFilled);
        }
        if (!result.IsOK)
        {
            throw new DiagnosticsException($"Failed to get the debugger stack trace for thread {threadId:x8}: {result}");
        }
        if (framesFilled > debuggerFrames.Length)
        {
            throw new DiagnosticsException(
                $"Debugger stack trace for thread {threadId:x8} returned {framesFilled} frames for a {debuggerFrames.Length}-frame buffer.");
        }

        return new Stack(debuggerFrames, (int)framesFilled);
    }

    private sealed class Stack : IStack
    {
        private readonly DebuggerStackFrame[] _frames;

        internal Stack(DebuggerStackFrame[] frames, int frameCount)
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
            return new StackFrame(_frames, index);
        }
    }

    private sealed class StackFrame : IStackFrame
    {
        private readonly DebuggerStackFrame[] _frames;
        private readonly int _index;

        internal StackFrame(DebuggerStackFrame[] frames, int index)
        {
            _frames = frames;
            _index = index;
        }

        public ulong InstructionPointer => _frames[_index].InstructionPointer;
        public ulong StackPointer => _frames[_index].StackPointer;
        public ulong ModuleBase => throw new NotImplementedException();

        public void GetMethodName(out string moduleName, out string methodName, out ulong displacement)
        {
            throw new NotImplementedException();
        }
    }
}
