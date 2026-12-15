// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.DataContractReader.Legacy.CLRDataILOffsetMarker;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

internal static unsafe class DacMethodLocation
{
    internal static bool TryGetILLocation(RuntimeWrapper runtime, ClrDataAddress ip, Version? version, [NotNullWhen(true)] out IXCLRDataModule? module, out uint token, out uint ilOffset)
    {
        module = null;
        token = ilOffset = 0;
        return runtime.GetClrDataProcess(out IXCLRDataProcess process) == 0 &&
            process.TryGetMethodInstance(ip, out IXCLRDataMethodInstance? method) &&
            TryGetILLocation(method, ip, version, out module, out token, out ilOffset);
    }

    internal static bool TryGetILLocation(IXCLRDataMethodInstance method, ClrDataAddress ip, Version? version, [NotNullWhen(true)] out IXCLRDataModule? module, out uint token, out uint ilOffset)
    {
        module = null;
        token = 0;
        if (!TryGetILOffset(method, ip, version, out ilOffset))
        {
            return false;
        }

        DacComNullableByRef<IXCLRDataModule> moduleRef = new(isNullRef: false);
        uint methodToken = 0;
        if (method.GetTokenAndScope(&methodToken, moduleRef) != 0 || moduleRef.Interface is null)
        {
            return false;
        }
        module = moduleRef.Interface;
        token = methodToken;
        return true;
    }

    private static bool TryGetILOffset(IXCLRDataMethodInstance method, ClrDataAddress ip, Version? version, out uint offset)
    {
        uint ilOffset = 0;
        bool mapped = false;
        // Before .NET 5 the direct API could succeed with the wrong offset. Newer runtimes
        // prefer it because the map can be ambiguous at a sequence point boundary.
        if ((version is null || version.Major < 5) && method.TryGetILAddressMap(out ClrDataILAddressMap[]? map))
        {
            foreach (ClrDataILAddressMap entry in map)
            {
                if (entry.startAddress <= ip && (ip < entry.endAddress || entry.endAddress <= entry.startAddress))
                {
                    ilOffset = entry.ilOffset;
                    mapped = true;
                    break;
                }
            }
        }
        if (!mapped)
        {
            int hr = method.GetILOffsetsByAddress(ip, 1, null, &ilOffset);
            if (hr != 0)
            {
                Trace.TraceInformation($"GetILOffsetsByAddress({(ulong)ip:x}) failed: {hr:x8}; looking up the first source line.");
                ilOffset = 0;
            }
        }

        offset = 0;
        switch ((CLRDataILOffsetMarker)ilOffset)
        {
            case CLRDATA_IL_OFFSET_NO_MAPPING:
                return false;
            case CLRDATA_IL_OFFSET_PROLOG:
                return true;
            case CLRDATA_IL_OFFSET_EPILOG:
                if (!method.TryGetILAddressMap(out ClrDataILAddressMap[]? epilogMap))
                {
                    return false;
                }
                foreach (ClrDataILAddressMap entry in epilogMap)
                {
                    uint candidate = entry.ilOffset;
                    if (candidate < (uint)CLRDATA_IL_OFFSET_EPILOG && candidate > offset)
                    {
                        offset = candidate;
                    }
                }
                return true;
            default:
                offset = ilOffset;
                return true;
        }
    }
}
