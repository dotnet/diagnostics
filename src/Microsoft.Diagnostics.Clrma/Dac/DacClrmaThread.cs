// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static System.HResults;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.Clrma.Dac;

[GeneratedComClass]
internal sealed partial class DacClrmaThread(DacClrmaProvider provider, uint osThreadId) : ICLRMAClrThread
{
    private const int MaxStackFrames = 1000;
    private const CLRDataStackWalkFlag ClrDataSimpFrameAll = (CLRDataStackWalkFlag)(0x1 | 0x2 | 0x4 | 0x8);
    private const uint FrameDataRequest = 0xf0000000;

    private ClrDataAddress _lastThrownObject;
    private ClrDataAddress _firstNestedException;
    private List<ClrmaStackFrame>? _stackFrames;
    private List<ClrDataAddress>? _nestedExceptions;

    public unsafe int Initialize()
    {
        DacpThreadStoreData threadStore = default;
        int hr = provider.SosDac.GetThreadStoreData(&threadStore);
        if (hr < 0)
        {
            return hr;
        }

        DacpThreadData threadData = default;
        ClrDataAddress curThread = threadStore.firstThread;
        while (curThread != 0)
        {
            hr = provider.SosDac.GetThreadData(curThread, &threadData);
            if (hr != 0)
            {
                return hr;
            }
            if (threadData.osThreadId == osThreadId)
            {
                if (threadData.lastThrownObjectHandle != 0)
                {
                    provider.ReadPointer(threadData.lastThrownObjectHandle, out _lastThrownObject);
                }
                _firstNestedException = threadData.firstNestedException;
                return S_OK;
            }
            curThread = threadData.nextThread;
        }

        return E_FAIL;
    }

    public int GetDebuggerCommand(out string? pValue)
    {
        pValue = null;
        return E_NOTIMPL;
    }

    public int GetOSThreadId(out uint pValue)
    {
        pValue = osThreadId;
        return S_OK;
    }

    public int GetFrameCount(out uint pCount)
    {
        List<ClrmaStackFrame> frames = GetStackFrames();
        pCount = (uint)frames.Count;
        return pCount != 0 ? S_OK : S_FALSE;
    }

    public int Frame(uint nFrame, out ulong pAddrIP, out ulong pAddrSP, out string? bstrModule, out string? bstrFunction, out ulong pDisplacement)
    {
        pAddrIP = 0;
        pAddrSP = 0;
        bstrModule = null;
        bstrFunction = null;
        pDisplacement = 0;

        List<ClrmaStackFrame> frames = GetStackFrames();
        if (nFrame >= (uint)frames.Count)
        {
            return E_BOUNDS;
        }

        ClrmaStackFrame frame = frames[(int)nFrame];
        pAddrIP = frame.IP;
        pAddrSP = frame.SP;
        bstrModule = frame.Module;
        bstrFunction = frame.Function;
        pDisplacement = frame.Displacement;
        return S_OK;
    }

    public int GetCurrentException(out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        if (_lastThrownObject != 0)
        {
            ppClrException = new DacClrmaException(provider, _lastThrownObject);
            return S_OK;
        }
        return S_FALSE;
    }

    public int GetNestedExceptionCount(out ushort pCount)
    {
        pCount = 0;
        int hr = TryGetNestedExceptions(out List<ClrDataAddress>? nested);
        if (hr < 0 || nested is null)
        {
            return hr;
        }

        pCount = (ushort)nested.Count;
        return pCount != 0 ? S_OK : S_FALSE;
    }

    public int NestedException(ushort nIndex, out ICLRMAClrException? ppClrException)
    {
        ppClrException = null;
        int hr = TryGetNestedExceptions(out List<ClrDataAddress>? nested);
        if (hr < 0 || nested is null)
        {
            return hr;
        }
        if (nIndex >= nested.Count)
        {
            return E_BOUNDS;
        }

        ppClrException = new DacClrmaException(provider, nested[nIndex]);
        return S_OK;
    }

    private unsafe int TryGetNestedExceptions(out List<ClrDataAddress>? nested)
    {
        if (_nestedExceptions is null)
        {
            List<ClrDataAddress> list = [];
            ClrDataAddress cur = _firstNestedException;
            while (cur != 0)
            {
                ClrDataAddress obj = 0;
                ClrDataAddress next = 0;
                int hr = provider.SosDac.GetNestedExceptionData(cur, &obj, &next);
                if (hr < 0)
                {
                    nested = null;
                    return hr;
                }
                list.Add(obj);
                cur = next;
            }
            _nestedExceptions = list;
        }

        nested = _nestedExceptions;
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

        if (provider.Threads is not IThreadService threads ||
            !TryGetContextInfo(provider.Architecture, out int contextSize, out uint contextFlags))
        {
            return frames;
        }

        DacComNullableByRef<IXCLRDataTask> taskRef = new(isNullRef: false);
        if (provider.ClrData.GetTaskByOSThreadID(osThreadId, taskRef) != 0 || taskRef.Interface is not IXCLRDataTask task)
        {
            return frames;
        }

        DacComNullableByRef<IXCLRDataStackWalk> walkRef = new(isNullRef: false);
        if (task.CreateStackWalk(ClrDataSimpFrameAll, walkRef) != 0 || walkRef.Interface is not IXCLRDataStackWalk stackWalk)
        {
            return frames;
        }

        byte[] context = new byte[contextSize];
        int count = 0;
        do
        {
            if (stackWalk.GetContext(contextFlags, (uint)context.Length, null, context) != 0 ||
                !threads.TryGetRegisterValue(context, threads.InstructionPointerIndex, out ulong ip) ||
                !threads.TryGetRegisterValue(context, threads.StackPointerIndex, out ulong sp))
            {
                break;
            }

            if (provider.Architecture == Architecture.Arm)
            {
                ip &= ~1UL;
            }

            ClrDataAddress frameAddr = default;
            if (stackWalk.Request(FrameDataRequest, 0, null, (uint)sizeof(ClrDataAddress), (byte*)&frameAddr) >= 0 && frameAddr != 0)
            {
                continue;
            }

            ClrDataAddress md = 0;
            if (provider.SosDac.GetMethodDescPtrFromIP(ToClrDataAddress(ip, provider.PointerSize), &md) != 0 || md == 0)
            {
                continue;
            }

            frames.Add(provider.GetMethodDescInfo(md, ip, sp, stripFunctionParameters: false));
        }
        while (count++ < MaxStackFrames && stackWalk.Next() == 0);

        return frames;
    }

    private static bool TryGetContextInfo(Architecture architecture, out int size, out uint flags)
    {
        (size, flags) = architecture switch
        {
            Architecture.X64 => (1232, 0x00100001u),
            Architecture.X86 => (716, 0x00010001u),
            Architecture.Arm64 => (912, 0x00400001u),
            Architecture.Arm => (416, 0x00200001u),
            (Architecture)6 /* LoongArch64 */ => (808, 0x00800001u),
            (Architecture)9 /* RiscV64 */ => (808, 0x01000001u),
            _ => (0, 0u),
        };
        return size != 0;
    }
}
