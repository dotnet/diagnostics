// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using static Microsoft.Diagnostics.DataContractReader.Legacy.CLRDataILOffsetMarker;

namespace SOS.Hosting
{
    internal static unsafe class DacMethodLocation
    {
        internal static bool TryGetILLocation(RuntimeWrapper runtime, ClrDataAddress ip, Version version, out IXCLRDataModule module, out uint token, out uint ilOffset)
        {
            module = null;
            token = ilOffset = 0;
            if (runtime.GetClrDataProcess(out IXCLRDataProcess process) != 0)
            {
                return false;
            }

            ulong handle = 0;
            if (process.StartEnumMethodInstancesByAddress(ip, null, &handle) != 0)
            {
                return false;
            }

            DacComNullableByRef<IXCLRDataMethodInstance> methodRef = new(isNullRef: false);
            try
            {
                if (process.EnumMethodInstanceByAddress(&handle, methodRef) != 0)
                {
                    return false;
                }
            }
            finally
            {
                process.EndEnumMethodInstancesByAddress(handle);
            }

            if (methodRef.Interface is not IXCLRDataMethodInstance method ||
                !TryGetILOffset(method, ip, version, out ilOffset))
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

        private static bool TryGetILOffset(IXCLRDataMethodInstance method, ClrDataAddress ip, Version version, out uint offset)
        {
            uint ilOffset = 0;
            bool mapped = false;
            // Before .NET 5 the direct API could succeed with the wrong offset. Newer runtimes
            // prefer it because the map can be ambiguous at a sequence point boundary.
            if ((version is null || version.Major < 5) && TryReadMap(method, out ClrDataILAddressMap[] map, out uint count))
            {
                for (int i = 0; i < count; i++)
                {
                    ClrDataILAddressMap entry = map[i];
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
                    if (!TryReadMap(method, out ClrDataILAddressMap[] epilogMap, out uint epilogMapCount))
                    {
                        return false;
                    }
                    for (int i = 0; i < epilogMapCount; i++)
                    {
                        uint candidate = epilogMap[i].ilOffset;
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

        private static bool TryReadMap(IXCLRDataMethodInstance method, out ClrDataILAddressMap[] map, out uint count)
        {
            map = new ClrDataILAddressMap[16];
            uint needed = 0;
            count = 0;
            if (method.GetILAddressMap((uint)map.Length, &needed, map) != 0)
            {
                return false;
            }
            if (needed > map.Length)
            {
                if (needed > Array.MaxLength)
                {
                    return false;
                }
                map = new ClrDataILAddressMap[needed];
                if (method.GetILAddressMap((uint)map.Length, &needed, map) != 0 || needed > map.Length)
                {
                    return false;
                }
            }
            count = needed;
            return true;
        }
    }
}
