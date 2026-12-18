// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

namespace Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

public static unsafe class NativeDebugSystemObjectsExtensions
{
    public static int GetThreadSystemIdByIndex(this INativeDebugSystemObjects systemObjects, uint threadIndex, out uint systemId)
    {
        uint engineId = 0;
        uint sysId = 0;
        int hr = systemObjects.GetThreadIdsByIndex(threadIndex, 1, &engineId, &sysId);
        systemId = sysId;
        return hr;
    }
}
