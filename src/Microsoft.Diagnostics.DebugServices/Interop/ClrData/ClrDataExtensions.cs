// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace Microsoft.Diagnostics.DebugServices.Interop.ClrData;

public static unsafe class ClrDataExtensions
{
    public static bool TryGetMethodInstance(this IXCLRDataProcess process, ClrDataAddress ip, [NotNullWhen(true)] out IXCLRDataMethodInstance? method)
    {
        method = null;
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

        method = methodRef.Interface;
        return method is not null;
    }

    public static bool TryGetILAddressMap(this IXCLRDataMethodInstance method, [NotNullWhen(true)] out ClrDataILAddressMap[]? map)
    {
        map = null;
        uint needed = 0;
        if (method.GetILAddressMap(0, &needed, null) != 0 || needed > Array.MaxLength)
        {
            return false;
        }

        if (needed == 0)
        {
            map = [];
            return true;
        }

        ClrDataILAddressMap[] result = new ClrDataILAddressMap[needed];
        if (method.GetILAddressMap((uint)result.Length, &needed, result) != 0 || needed > result.Length)
        {
            return false;
        }

        if (needed < result.Length)
        {
            Array.Resize(ref result, (int)needed);
        }

        map = result;
        return true;
    }
}
