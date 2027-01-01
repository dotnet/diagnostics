// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class GCInfoData
{
    public SOSGCInfoHeader Header { get; init; }
    public SOSCodeRange[] InterruptibleRanges { get; init; } = [];
    public SOSGCSlotLifetime[] SlotLifetimes { get; init; } = [];
    public uint[] SafePoints { get; init; } = [];
    public bool HasX86Info { get; init; }
    public SOSGCInfoX86Header X86Header { get; init; }
    public uint[] X86Epilogs { get; init; } = [];
    public SOSGCInfoX86Transition[] X86Transitions { get; init; } = [];

    /// <summary>
    /// Queries ISOSDacInterface18 (and ISOSDacInterface19 on x86) for GC info.
    /// Returns S_OK on success, S_FALSE if ISOSDacInterface18 is not supported by the DAC,
    /// or a failing HRESULT on error.
    /// </summary>
    public static unsafe int TryCreateFromInterface18(
        ISOSDacInterface dac,
        Architecture architecture,
        ClrDataAddress methodIp,
        out GCInfoData? result)
    {
        result = null;
        if (dac is not ISOSDacInterface18 dac18)
        {
            return HResult.S_FALSE;
        }

        SOSGCInfoHeader header = new() { SizeOf = (uint)sizeof(SOSGCInfoHeader) };
        int hr = dac18.GetGCInfoHeader(methodIp, &header);
        if (hr < 0)
        {
            return hr;
        }

        hr = TryFetchArray<SOSCodeRange>(
            (uint c, SOSCodeRange[]? buf, uint* f) => dac18.GetGCInfoInterruptibleRanges(methodIp, c, buf, f),
            out SOSCodeRange[] ranges);
        if (hr < 0)
        {
            return hr;
        }

        hr = TryFetchArray<SOSGCSlotLifetime>(
            (uint c, SOSGCSlotLifetime[]? buf, uint* f) => dac18.GetGCInfoSlotLifetimes(methodIp, c, buf, f),
            out SOSGCSlotLifetime[] lifetimes);
        if (hr < 0)
        {
            return hr;
        }

        hr = TryFetchArray<uint>(
            (uint c, uint[]? buf, uint* f) => dac18.GetGCInfoSafePoints(methodIp, c, buf, f),
            out uint[] safePoints);
        if (hr < 0)
        {
            return hr;
        }

        bool hasX86 = false;
        SOSGCInfoX86Header x86Header = default;
        uint[] x86Epilogs = [];
        SOSGCInfoX86Transition[] x86Transitions = [];

        if (architecture == Architecture.X86 && dac is ISOSDacInterface19 dac19)
        {
            x86Header.SizeOf = (uint)sizeof(SOSGCInfoX86Header);
            hr = dac19.GetGCInfoX86Header(methodIp, &x86Header);
            if (hr != HResult.E_NOTIMPL && hr != HResult.E_NOINTERFACE)
            {
                if (hr < 0)
                {
                    return hr;
                }

                hr = TryFetchArray<uint>(
                    (uint c, uint[]? buf, uint* f) => dac19.GetGCInfoX86Epilogs(methodIp, c, buf, f),
                    out x86Epilogs);
                if (hr < 0)
                {
                    return hr;
                }

                hr = TryFetchArray<SOSGCInfoX86Transition>(
                    (uint c, SOSGCInfoX86Transition[]? buf, uint* f) => dac19.GetGCInfoX86Transitions(methodIp, c, buf, f),
                    out x86Transitions);
                if (hr < 0)
                {
                    return hr;
                }

                hasX86 = true;
            }
        }

        result = new GCInfoData
        {
            Header = header,
            InterruptibleRanges = ranges,
            SlotLifetimes = lifetimes,
            SafePoints = safePoints,
            HasX86Info = hasX86,
            X86Header = x86Header,
            X86Epilogs = x86Epilogs,
            X86Transitions = x86Transitions,
        };
        return HResult.S_OK;
    }

    private unsafe delegate int FetchArrayCallback<T>(uint count, T[]? buffer, uint* fetched);

    private static unsafe int TryFetchArray<T>(FetchArrayCallback<T> fetch, out T[] result)
    {
        result = [];
        uint count = 0;
        int hr = fetch(0, null, &count);
        if (hr < 0)
        {
            return hr;
        }
        if (count > 0)
        {
            T[] buffer = new T[count];
            uint fetched = 0;
            hr = fetch(count, buffer, &fetched);
            if (hr != 0 || fetched > count)
            {
                return hr < 0 ? hr : HResult.E_FAIL;
            }
            if (fetched < count)
            {
                Array.Resize(ref buffer, (int)fetched);
            }
            result = buffer;
        }
        return HResult.S_OK;
    }
}
