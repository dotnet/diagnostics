// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.SymUnmanaged;

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("00000001-0000-0000-C000-000000000046")]
internal partial interface IClassFactory
{
    [PreserveSig]
    int CreateInstance(nint pUnkOuter, in Guid riid, out nint ppvObject);

    [PreserveSig]
    int LockServer(int fLock);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("AA544D42-28CB-11d3-BD22-0000F80849BD")]
internal unsafe partial interface ISymUnmanagedBinder
{
    [PreserveSig]
    int GetReaderForFile(nint importer, char* fileName, char* searchPath, out ISymUnmanagedReader? pRetVal);

    [PreserveSig]
    int GetReaderFromStream(nint importer, nint pstream, out ISymUnmanagedReader? pRetVal);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("B4CE6286-2A6B-3712-A3B7-1EE1DAD467B5")]
internal unsafe partial interface ISymUnmanagedReader
{
    [PreserveSig]
    int GetDocument(char* url, Guid language, Guid languageVendor, Guid documentType, out nint pRetVal);

    [PreserveSig]
    int GetDocuments(uint cDocs, out uint pcDocs, nint* pDocs);

    [PreserveSig]
    int GetUserEntryPoint(out uint pToken);

    [PreserveSig]
    int GetMethod(uint token, out ISymUnmanagedMethod? pRetVal);

    [PreserveSig]
    int GetMethodByVersion(uint token, int version, out ISymUnmanagedMethod? pRetVal);

    [PreserveSig]
    int GetVariables(uint parent, uint cVars, out uint pcVars, nint* pVars);

    [PreserveSig]
    int GetGlobalVariables(uint cVars, out uint pcVars, nint* pVars);

    [PreserveSig]
    int GetMethodFromDocumentPosition(ISymUnmanagedDocument document, uint line, uint column, out ISymUnmanagedMethod? pRetVal);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("40DE4037-7C81-3E1E-B022-AE1ABFF2CA08")]
internal unsafe partial interface ISymUnmanagedDocument
{
    [PreserveSig]
    int GetURL(uint cchUrl, out uint pcchUrl, char* szUrl);

    [PreserveSig]
    int GetDocumentType(out Guid pRetVal);

    [PreserveSig]
    int GetLanguage(out Guid pRetVal);

    [PreserveSig]
    int GetLanguageVendor(out Guid pRetVal);

    [PreserveSig]
    int GetCheckSumAlgorithmId(out Guid pRetVal);

    [PreserveSig]
    int GetCheckSum(uint cData, out uint pcData, byte* data);

    [PreserveSig]
    int FindClosestLine(uint line, out uint pRetVal);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("B62B923C-B500-3158-A543-24F307A8B7E1")]
internal unsafe partial interface ISymUnmanagedMethod
{
    [PreserveSig]
    int GetToken(out uint pToken);

    [PreserveSig]
    int GetSequencePointCount(out uint pRetVal);

    [PreserveSig]
    int GetRootScope(out ISymUnmanagedScope? pRetVal);

    [PreserveSig]
    int GetScopeFromOffset(uint offset, out ISymUnmanagedScope? pRetVal);

    [PreserveSig]
    int GetOffset(ISymUnmanagedDocument document, uint line, uint column, out uint pRetVal);

    [PreserveSig]
    int GetRanges(ISymUnmanagedDocument document, uint line, uint column, uint cRanges, out uint pcRanges, uint* ranges);

    [PreserveSig]
    int GetParameters(uint cParams, out uint pcParams, nint* parameters);

    [PreserveSig]
    int GetNamespace(out nint pRetVal);

    [PreserveSig]
    int GetSourceStartEnd(nint* docs, uint* lines, uint* columns, out int pRetVal);

    [PreserveSig]
    int GetSequencePoints(uint cPoints, out uint pcPoints, uint* offsets, nint* documents, uint* lines, uint* columns, uint* endLines, uint* endColumns);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("68005D0F-B8E0-3B01-84D5-A11A94154942")]
internal unsafe partial interface ISymUnmanagedScope
{
    [PreserveSig]
    int GetMethod(out ISymUnmanagedMethod? pRetVal);

    [PreserveSig]
    int GetParent(out ISymUnmanagedScope? pRetVal);

    [PreserveSig]
    int GetChildren(uint cChildren, out uint pcChildren, nint* children);

    [PreserveSig]
    int GetStartOffset(out uint pRetVal);

    [PreserveSig]
    int GetEndOffset(out uint pRetVal);

    [PreserveSig]
    int GetLocalCount(out uint pRetVal);

    [PreserveSig]
    int GetLocals(uint cLocals, out uint pcLocals, nint* locals);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("9F60EEBE-2D9A-3F7C-BF58-80BC991C60BB")]
internal unsafe partial interface ISymUnmanagedVariable
{
    [PreserveSig]
    int GetName(uint cchName, out uint pcchName, char* szName);

    [PreserveSig]
    int GetAttributes(out uint pRetVal);

    [PreserveSig]
    int GetSignature(uint cSig, out uint pcSig, byte* sig);

    [PreserveSig]
    int GetAddressKind(out uint pRetVal);

    [PreserveSig]
    int GetAddressField1(out uint pRetVal);
}
