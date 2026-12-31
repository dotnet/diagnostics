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
internal sealed partial class CrashInfoClrmaException(IException exception) : ICLRMAClrException
{
    private CrashInfoClrmaException[]? _innerExceptions;

    public int GetDebuggerCommand(out string? pValue)
    {
        pValue = null;
        return S_FALSE;
    }

    public int GetAddress(out ulong pValue)
    {
        pValue = exception.Address;
        return S_OK;
    }

    public int GetHResult(out int pValue)
    {
        pValue = unchecked((int)exception.HResult);
        return S_OK;
    }

    public int GetType(out string? pValue)
    {
        pValue = exception.Type;
        return S_OK;
    }

    public int GetMessage(out string? pValue)
    {
        pValue = exception.Message;
        return S_OK;
    }

    public int GetFrameCount(out uint pCount)
    {
        pCount = (uint)exception.Stack.FrameCount;
        return pCount > 0 ? S_OK : S_FALSE;
    }

    public int Frame(uint nFrame, out ulong pAddrIP, out ulong pAddrSP, out string? pModule, out string? pFunction, out ulong pDisplacement)
    {
        pAddrIP = 0;
        pAddrSP = 0;
        pModule = null;
        pFunction = null;
        pDisplacement = 0;

        IStackFrame frame;
        try
        {
            frame = exception.Stack.GetStackFrame((int)nFrame);
        }
        catch (ArgumentOutOfRangeException)
        {
            return E_BOUNDS;
        }

        pAddrIP = frame.InstructionPointer;
        pAddrSP = frame.StackPointer;
        frame.GetMethodName(out string? moduleName, out string? functionName, out pDisplacement);
        pModule = moduleName ?? $"module_{frame.ModuleBase:X16}";
        pFunction = functionName ?? $"function_{frame.InstructionPointer:X16}";
        return S_OK;
    }

    public int GetInnerExceptionCount(out ushort pCount)
    {
        pCount = (ushort)InnerExceptions.Length;
        return pCount > 0 ? S_OK : S_FALSE;
    }

    public int InnerException(ushort nIndex, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        if (nIndex >= InnerExceptions.Length)
        {
            return E_BOUNDS;
        }
        ppClrException = InnerExceptions[nIndex];
        return S_OK;
    }

    private CrashInfoClrmaException[] InnerExceptions =>
        _innerExceptions ??= exception.InnerExceptions.Select(ex => new CrashInfoClrmaException(ex)).ToArray();
}
