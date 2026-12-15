// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

public static unsafe class CorDebugExtensions
{
    public static int GetContext(this ICorDebugStackWalk walk, uint contextFlags, Span<byte> context, out uint contextSize)
    {
        fixed (byte* ptr = context)
        {
            return walk.GetContext(contextFlags, (uint)context.Length, out contextSize, ptr);
        }
    }

    public static List<ICorDebugInternalFrame2> GetActiveInternalFrames(this ICorDebugThread3 thread, int maxFrames = 1000)
    {
        List<ICorDebugInternalFrame2> result = [];
        nint[] buffer = new nint[maxFrames];
        fixed (nint* ptr = buffer)
        {
            if (thread.GetActiveInternalFrames((uint)buffer.Length, out uint count, ptr) < 0)
            {
                return result;
            }

            uint limit = Math.Min(count, (uint)buffer.Length);
            for (uint i = 0; i < limit; i++)
            {
                nint raw = buffer[i];
                if (raw == 0)
                {
                    continue;
                }
                try
                {
                    ICorDebugInternalFrame2? frame = ComInterfaceMarshaller<ICorDebugInternalFrame2>.ConvertToManaged((void*)raw);
                    if (frame is not null)
                    {
                        result.Add(frame);
                    }
                }
                finally
                {
                    Marshal.Release(raw);
                }
            }
        }
        return result;
    }

    public static string GetName(this ICorDebugModule module) =>
        ReadComString((count, buffer, needed) =>
        {
            int hr = module.GetName(count, out uint actual, buffer);
            *needed = hr >= 0 ? actual : 0;
            return hr;
        }) ?? string.Empty;

    public static IMetaDataImport? GetMetaDataImport(this ICorDebugModule module)
    {
        Guid iid = typeof(IMetaDataImport).GUID;
        if (module.GetMetaDataInterface(in iid, out nint raw) < 0 || raw == 0)
        {
            return null;
        }
        try
        {
            return ComInterfaceMarshaller<IMetaDataImport>.ConvertToManaged((void*)raw);
        }
        finally
        {
            Marshal.Release(raw);
        }
    }

    public static int GetValue(this ICorDebugGenericValue value, Span<byte> buffer)
    {
        fixed (byte* ptr = buffer)
        {
            return value.GetValue(ptr);
        }
    }

    public static int GetString(this ICorDebugStringValue stringValue, out string? text)
    {
        text = null;
        int hr = stringValue.GetLength(out uint length);
        if (hr < 0)
        {
            return hr;
        }

        if (length >= int.MaxValue)
        {
            return unchecked((int)0x8007000E); // E_OUTOFMEMORY
        }

        int needed = (int)length + 1;
        if (needed <= StackStringCapacity)
        {
            char* buffer = stackalloc char[StackStringCapacity];
            hr = stringValue.GetString(StackStringCapacity, out uint actual, buffer);
            if (hr < 0)
            {
                return hr;
            }
            text = ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)Math.Min(actual, (uint)StackStringCapacity)));
            return 0;
        }

        char[] rented = ArrayPool<char>.Shared.Rent(needed);
        try
        {
            fixed (char* ptr = rented)
            {
                hr = stringValue.GetString((uint)rented.Length, out uint actual, ptr);
                if (hr < 0)
                {
                    return hr;
                }
                text = ReadNullTerminatedString(rented.AsSpan(0, (int)Math.Min(actual, (uint)rented.Length)));
                return 0;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    public static bool IsNullReference(this ICorDebugValue value) =>
        value is ICorDebugReferenceValue refValue && refValue.IsNull(out int isNull) >= 0 && isNull != 0;

    public static int DereferenceAndUnbox(this ICorDebugValue value, out ICorDebugValue? output, out bool isNull)
    {
        output = null;
        isNull = false;

        if (value is ICorDebugReferenceValue refValue)
        {
            int hr = refValue.IsNull(out int nullFlag);
            if (hr < 0)
            {
                return hr;
            }
            if (nullFlag != 0)
            {
                isNull = true;
                output = value;
                return 0;
            }
            hr = refValue.Dereference(out ICorDebugValue deref);
            if (hr < 0)
            {
                return hr;
            }
            return deref.DereferenceAndUnbox(out output, out _);
        }

        if (value is ICorDebugBoxValue boxValue)
        {
            int hr = boxValue.GetObject(out ICorDebugObjectValue unboxed);
            if (hr < 0)
            {
                return hr;
            }
            return unboxed.DereferenceAndUnbox(out output, out _);
        }

        output = value;
        return 0;
    }

    public static int Next(this ICorDebugValueEnum enumerator, out ICorDebugValue? value)
    {
        ICorDebugValue[] buffer = new ICorDebugValue[1];
        int hr = enumerator.Next(1, buffer, out uint fetched);
        value = hr == 0 && fetched > 0 ? buffer[0] : null;
        return hr;
    }

    public static int Next(this ICorDebugTypeEnum enumerator, out ICorDebugType? type)
    {
        ICorDebugType[] buffer = new ICorDebugType[1];
        int hr = enumerator.Next(1, buffer, out uint fetched);
        type = hr == 0 && fetched > 0 ? buffer[0] : null;
        return hr;
    }
}
