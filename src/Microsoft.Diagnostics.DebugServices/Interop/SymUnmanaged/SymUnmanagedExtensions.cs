// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.DebugServices.Interop.SymUnmanaged;

internal static unsafe class SymUnmanagedExtensions
{
    public static bool TryGetMethod(this ISymUnmanagedReader reader, uint token, [NotNullWhen(true)] out ISymUnmanagedMethod? method) =>
        reader.GetMethod(token, out method) >= 0 && method is not null;

    public static bool TryGetMethodFromDocumentPosition(
        this ISymUnmanagedReader reader,
        ISymUnmanagedDocument document,
        uint line,
        uint column,
        [NotNullWhen(true)] out ISymUnmanagedMethod? method) =>
        reader.GetMethodFromDocumentPosition(document, line, column, out method) >= 0 && method is not null;

    public static List<ISymUnmanagedDocument> GetDocuments(this ISymUnmanagedReader reader) =>
        ReadComArray<ISymUnmanagedDocument>(
            (capacity, ptr, out count) => reader.GetDocuments(capacity, out count, ptr));

    public static string? GetUrl(this ISymUnmanagedDocument document) =>
        ReadComString((count, buffer, needed) =>
        {
            int hr = document.GetURL(count, out uint actual, buffer);
            *needed = actual;
            return hr;
        });

    public static bool TryFindClosestLine(this ISymUnmanagedDocument document, uint line, out uint closestLine) =>
        document.FindClosestLine(line, out closestLine) >= 0;

    public static bool TryGetToken(this ISymUnmanagedMethod method, out uint token) =>
        method.GetToken(out token) >= 0;

    public static bool TryGetOffset(this ISymUnmanagedMethod method, ISymUnmanagedDocument document, uint line, uint column, out uint offset) =>
        method.GetOffset(document, line, column, out offset) >= 0 && offset != uint.MaxValue;

    public static bool TryGetRootScope(this ISymUnmanagedMethod method, [NotNullWhen(true)] out ISymUnmanagedScope? rootScope) =>
        method.GetRootScope(out rootScope) >= 0 && rootScope is not null;

    public static bool TryGetSourceLine(this ISymUnmanagedMethod method, long ilOffset, out int lineNumber, out string fileName)
    {
        lineNumber = 0;
        fileName = string.Empty;

        if (ilOffset < 0 || method.GetSequencePointCount(out uint seqPointCount) < 0 || seqPointCount == 0)
        {
            return false;
        }

        uint[] offsets = new uint[seqPointCount];
        nint[] documents = new nint[seqPointCount];
        uint[] lines = new uint[seqPointCount];
        uint[] columns = new uint[seqPointCount];
        uint[] endLines = new uint[seqPointCount];
        uint[] endColumns = new uint[seqPointCount];
        uint actualCount = 0;

        try
        {
            fixed (uint* offsetsPtr = offsets)
            fixed (nint* docsPtr = documents)
            fixed (uint* linesPtr = lines)
            fixed (uint* colsPtr = columns)
            fixed (uint* endLinesPtr = endLines)
            fixed (uint* endColsPtr = endColumns)
            {
                if (method.GetSequencePoints(seqPointCount, out actualCount, offsetsPtr, docsPtr, linesPtr, colsPtr, endLinesPtr, endColsPtr) < 0)
                {
                    return false;
                }
            }

            const uint HiddenLine = 0x00feefee;
            int bestSoFar = -1;
            int limit = (int)Math.Min(actualCount, seqPointCount);
            for (int i = 0; i < limit; i++)
            {
                if (offsets[i] > (ulong)ilOffset)
                {
                    break;
                }
                if (lines[i] != HiddenLine)
                {
                    bestSoFar = i;
                }
            }

            if (bestSoFar < 0 || documents[bestSoFar] == 0)
            {
                return false;
            }

            ISymUnmanagedDocument? document = ComInterfaceMarshaller<ISymUnmanagedDocument>.ConvertToManaged((void*)documents[bestSoFar]);
            string? url = document?.GetUrl();
            if (string.IsNullOrEmpty(url))
            {
                return false;
            }

            fileName = url;
            lineNumber = (int)lines[bestSoFar];
            return lineNumber != 0;
        }
        finally
        {
            int limit = (int)Math.Min(actualCount, seqPointCount);
            for (int i = 0; i < limit; i++)
            {
                if (documents[i] != 0)
                {
                    Marshal.Release(documents[i]);
                }
            }
        }
    }

    public static List<ISymUnmanagedVariable> GetLocals(this ISymUnmanagedScope scope) =>
        ReadComArray<ISymUnmanagedVariable>(
            (capacity, ptr, out count) => scope.GetLocals(capacity, out count, ptr));

    public static List<ISymUnmanagedScope> GetChildren(this ISymUnmanagedScope scope) =>
        ReadComArray<ISymUnmanagedScope>(
            (capacity, ptr, out count) => scope.GetChildren(capacity, out count, ptr));

    public static string? GetName(this ISymUnmanagedVariable variable) =>
        ReadComString((count, buffer, needed) =>
        {
            int hr = variable.GetName(count, out uint actual, buffer);
            *needed = actual;
            return hr;
        });

    public static bool TryGetSlot(this ISymUnmanagedVariable variable, out uint slot) =>
        variable.GetAddressField1(out slot) >= 0;

    private delegate int ComArrayGetter(uint capacity, nint* buffer, out uint count);

    private static List<T> ReadComArray<T>(ComArrayGetter getter) where T : class
    {
        List<T> result = [];
        if (getter(0, null, out uint count) < 0 || count == 0)
        {
            return result;
        }

        nint[] rawItems = new nint[count];
        uint actualCount = 0;
        fixed (nint* ptr = rawItems)
        {
            if (getter(count, ptr, out actualCount) < 0)
            {
                return result;
            }
        }

        uint limit = Math.Min(actualCount, count);
        try
        {
            for (uint i = 0; i < limit; i++)
            {
                if (rawItems[i] != 0 &&
                    ComInterfaceMarshaller<T>.ConvertToManaged((void*)rawItems[i]) is T item)
                {
                    result.Add(item);
                }
            }
        }
        finally
        {
            for (uint i = 0; i < limit; i++)
            {
                if (rawItems[i] != 0)
                {
                    Marshal.Release(rawItems[i]);
                }
            }
        }

        return result;
    }
}
