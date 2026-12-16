// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using static System.HResults;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.Clrma.Dac;

[GeneratedComClass]
internal sealed partial class DacClrmaException(DacClrmaProvider provider, ClrDataAddress address) : ICLRMAClrException
{
    private const int MaxStackFrames = 1000;

    private DacpExceptionObjectData _exceptionData;
    private string? _typeName;
    private string? _message;
    private bool _initialized;
    private List<ClrmaStackFrame>? _stackFrames;
    private List<ClrDataAddress>? _innerExceptions;

    public int GetDebuggerCommand(out string? pValue)
    {
        pValue = null;
        return E_NOTIMPL;
    }

    public int GetAddress(out ulong pValue)
    {
        pValue = ToTargetAddress(address, provider.PointerSize);
        return S_OK;
    }

    public int GetHResult(out int pValue)
    {
        pValue = 0;
        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }
        pValue = _exceptionData.HResult;
        return S_OK;
    }

    public int GetType(out string? pValue)
    {
        pValue = null;
        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }
        pValue = _typeName ?? "<Unknown>";
        return S_OK;
    }

    public int GetMessage(out string? pValue)
    {
        pValue = null;
        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }
        pValue = _message;
        return pValue is not null ? S_OK : S_FALSE;
    }

    public int GetFrameCount(out uint pCount)
    {
        pCount = 0;
        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }
        List<ClrmaStackFrame> frames = GetStackFrames();
        pCount = (uint)frames.Count;
        return pCount != 0 ? S_OK : S_FALSE;
    }

    public int Frame(uint nFrame, out ulong pAddrIP, out ulong pAddrSP, out string? pModule, out string? pFunction, out ulong pDisplacement)
    {
        pAddrIP = 0;
        pAddrSP = 0;
        pModule = null;
        pFunction = null;
        pDisplacement = 0;

        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }

        List<ClrmaStackFrame> frames = GetStackFrames();
        if (nFrame >= (uint)frames.Count)
        {
            return E_BOUNDS;
        }

        ClrmaStackFrame frame = frames[(int)nFrame];
        pAddrIP = frame.IP;
        pAddrSP = frame.SP;
        pModule = frame.Module;
        pFunction = frame.Function;
        pDisplacement = frame.Displacement;
        return S_OK;
    }

    public int GetInnerExceptionCount(out ushort pCount)
    {
        pCount = 0;
        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }
        List<ClrDataAddress> innerExceptions = GetInnerExceptions();
        pCount = (ushort)innerExceptions.Count;
        return pCount != 0 ? S_OK : S_FALSE;
    }

    public int InnerException(ushort nIndex, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        int hr = EnsureInitialized();
        if (hr < 0)
        {
            return hr;
        }
        List<ClrDataAddress> innerExceptions = GetInnerExceptions();
        if (nIndex >= innerExceptions.Count)
        {
            return E_BOUNDS;
        }
        ppClrException = new DacClrmaException(provider, innerExceptions[nIndex]);
        return S_OK;
    }

    private List<ClrDataAddress> GetInnerExceptions()
    {
        if (_innerExceptions is null)
        {
            _innerExceptions = [];
            if (_exceptionData.InnerException != 0)
            {
                _innerExceptions.Add(_exceptionData.InnerException);
            }
        }
        return _innerExceptions;
    }

    private unsafe int EnsureInitialized()
    {
        if (_initialized)
        {
            return S_OK;
        }

        DacpObjectData objData = default;
        int hr = provider.SosDac.GetObjectData(address, &objData);
        if (hr < 0)
        {
            return hr;
        }

        if (provider.IsExceptionObject(objData.MethodTable))
        {
            if (provider.SosDac is not ISOSDacInterface2 dac2)
            {
                return E_NOINTERFACE;
            }
            DacpExceptionObjectData exData = default;
            hr = dac2.GetObjectExceptionData(address, &exData);
            if (hr < 0)
            {
                return hr;
            }
            _exceptionData = exData;
            _typeName = provider.GetMethodTableName(objData.MethodTable);
            _message = _exceptionData.Message == 0
                ? "<none>"
                : provider.GetStringObject(_exceptionData.Message);
        }

        _initialized = true;
        return S_OK;
    }

    private unsafe List<ClrmaStackFrame> GetStackFrames()
    {
        if (_stackFrames is not null)
        {
            return _stackFrames;
        }

        List<ClrmaStackFrame> frames = [];
        _stackFrames = frames;
        if (_exceptionData.StackTrace == 0)
        {
            return frames;
        }

        DacpObjectData arrayObjData = default;
        if (provider.SosDac.GetObjectData(_exceptionData.StackTrace, &arrayObjData) != 0 ||
            arrayObjData.ObjectType != DacpObjectType.OBJ_ARRAY ||
            arrayObjData.dwNumComponents == 0)
        {
            return frames;
        }

        ClrDataAddress arrayDataPtr = arrayObjData.ArrayDataPtr;

        // If the stack trace is object[] (.NET 9+), element 0 references the StackTraceElement array.
        if (provider.ObjectMethodTable != 0 && arrayObjData.ElementTypeHandle == provider.ObjectMethodTable)
        {
            if (!provider.ReadPointer(arrayDataPtr, out arrayDataPtr) || arrayDataPtr == 0)
            {
                return frames;
            }
        }

        bool isAsync = IsAsyncException(_exceptionData);
        ulong targetArrayData = ToTargetAddress(arrayDataPtr, provider.PointerSize);

        if (provider.PointerSize == 8)
        {
            Span<byte> header = stackalloc byte[16];
            if (!provider.Memory.ReadMemory(targetArrayData, header, out int read) || read < 16)
            {
                return frames;
            }
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(header);
            ulong elementPtr = targetArrayData + 16;
            Span<byte> elem = stackalloc byte[32];
            for (ulong i = 0; i < MaxStackFrames && i < size; i++, elementPtr += 32)
            {
                if (!provider.Memory.ReadMemory(elementPtr, elem, out read) || read < 24)
                {
                    continue;
                }
                ulong ip = BinaryPrimitives.ReadUInt64LittleEndian(elem);
                ulong sp = BinaryPrimitives.ReadUInt64LittleEndian(elem[8..]);
                ulong pFunc = BinaryPrimitives.ReadUInt64LittleEndian(elem[16..]);
                if (provider.Architecture == Architecture.X64 && isAsync)
                {
                    ip++;
                }
                frames.Add(provider.GetMethodDescInfo(pFunc, ip, sp, stripFunctionParameters: true));
            }
        }
        else
        {
            Span<byte> header = stackalloc byte[8];
            if (!provider.Memory.ReadMemory(targetArrayData, header, out int read) || read < 8)
            {
                return frames;
            }
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header);
            ulong elementPtr = targetArrayData + 8;
            Span<byte> elem = stackalloc byte[16];
            for (uint i = 0; i < MaxStackFrames && i < size; i++, elementPtr += 16)
            {
                if (!provider.Memory.ReadMemory(elementPtr, elem, out read) || read < 12)
                {
                    continue;
                }
                ulong ip = BinaryPrimitives.ReadUInt32LittleEndian(elem);
                ulong sp = BinaryPrimitives.ReadUInt32LittleEndian(elem[4..]);
                uint pFunc = BinaryPrimitives.ReadUInt32LittleEndian(elem[8..]);
                if (provider.Architecture == Architecture.X86 && (!isAsync || i != 0))
                {
                    ip++;
                }
                frames.Add(provider.GetMethodDescInfo(ToClrDataAddress(pFunc, 4), ip, sp, stripFunctionParameters: true));
            }
        }

        return frames;
    }

    private static bool IsAsyncException(in DacpExceptionObjectData excData)
    {
        const int ExceptionComPlus = unchecked((int)0xE0434352);
        if (excData.XCode != ExceptionComPlus)
        {
            return true;
        }

        return excData.HResult is
            COR_E_ARITHMETIC or
            COR_E_OVERFLOW or
            COR_E_DIVIDEBYZERO or
            COR_E_FORMAT or
            E_POINTER or
            COR_E_DATAMISALIGNED;
    }
}
