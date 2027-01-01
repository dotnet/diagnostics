// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Linq;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using static System.HResults;

namespace Microsoft.Diagnostics.Clrma.CrashInfo;

[GeneratedComClass]
internal sealed partial class CrashInfoClrmaThread(ICrashInfoService crashInfoService, IThread thread) : ICLRMAClrThread
{
    private CrashInfoClrmaException? _currentException;
    private CrashInfoClrmaException[]? _nestedExceptions;

    public uint ThreadId => thread.ThreadId;

    public int GetDebuggerCommand(out string? pValue)
    {
        pValue = null;
        return S_FALSE;
    }

    public int GetOSThreadId(out uint pValue)
    {
        pValue = ThreadId;
        return pValue > 0 ? S_OK : S_FALSE;
    }

    public int GetFrameCount(out uint pCount)
    {
        pCount = 0;
        return E_NOTIMPL;
    }

    public int Frame(uint nFrame, out ulong pAddrIP, out ulong pAddrSP, out string? bstrModule, out string? bstrFunction, out ulong pDisplacement)
    {
        pAddrIP = 0;
        pAddrSP = 0;
        bstrModule = null;
        bstrFunction = null;
        pDisplacement = 0;
        return E_NOTIMPL;
    }

    public int GetCurrentException(out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        if (_currentException is null)
        {
            IException? exception = null;
            try
            {
                exception = crashInfoService.GetThreadException(ThreadId);
            }
            catch (ArgumentOutOfRangeException)
            {
            }
            if (exception is null)
            {
                return S_FALSE;
            }
            _currentException = new CrashInfoClrmaException(exception);
        }
        ppClrException = _currentException;
        return S_OK;
    }

    public int GetNestedExceptionCount(out ushort pCount)
    {
        pCount = (ushort)NestedExceptions.Length;
        return pCount > 0 ? S_OK : S_FALSE;
    }

    public int NestedException(ushort nIndex, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        if (nIndex >= NestedExceptions.Length)
        {
            return E_BOUNDS;
        }
        ppClrException = NestedExceptions[nIndex];
        return S_OK;
    }

    private CrashInfoClrmaException[] NestedExceptions
    {
        get
        {
            if (_nestedExceptions is null)
            {
                try
                {
                    if (crashInfoService.GetThreadException(ThreadId) is null)
                    {
                        _nestedExceptions = [];
                    }
                    else
                    {
                        _nestedExceptions = crashInfoService
                            .GetNestedExceptions(ThreadId)
                            .Select(ex => new CrashInfoClrmaException(ex))
                            .ToArray();
                    }
                }
                catch (ArgumentOutOfRangeException)
                {
                    _nestedExceptions = [];
                }
            }
            return _nestedExceptions;
        }
    }
}
