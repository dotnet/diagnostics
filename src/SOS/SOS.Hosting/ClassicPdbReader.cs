// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.SymbolStore;
using Microsoft.SymbolStore.KeyGenerators;

namespace SOS.Hosting;

/// <summary>
/// Reads Classic Windows (MSF) PDBs on Windows via the bundled Microsoft.DiaSymReader.Native DLL,
/// locating PDB files exclusively through <see cref="ISymbolService"/> and safe local module paths.
/// </summary>
public static unsafe partial class ClassicPdbReader
{
    private const uint StgmRead = 0x00000000;
    private const uint StgmShareDenyWrite = 0x00000020;
    private const int NameCapacity = 2048;

    private static readonly Guid s_clsidCorSymBinderSxS = new("0A29FF9E-7F9C-4437-8B11-F424491E3931");

    private static readonly object s_binderLock = new();
    private static ISymUnmanagedBinder? s_binder;
    private static bool s_binderLoadAttempted;

    public static ISymbolFile? TryOpen(
        IServiceProvider services,
        ISymbolService symbols,
        IMemoryService memory,
        IMetaDataImport metadata,
        string moduleName,
        ulong peAddress,
        uint peSize,
        bool isFileLayout)
    {
        if (!OperatingSystem.IsWindows() || peAddress == 0 || peSize == 0 || string.IsNullOrEmpty(moduleName))
        {
            return null;
        }

        string? pdbPath = FindPdbPath(symbols, memory, moduleName, peAddress, peSize, isFileLayout);
        if (string.IsNullOrEmpty(pdbPath))
        {
            return null;
        }

        ISymUnmanagedBinder? binder = GetOrCreateBinder(services);
        if (binder is null)
        {
            return null;
        }

        if (SHCreateStreamOnFileEx(pdbPath, StgmRead | StgmShareDenyWrite, 0, create: false, template: 0, out nint streamPtr) < 0 || streamPtr == 0)
        {
            return null;
        }

        void* nativeMetadata = ComInterfaceMarshaller<IMetaDataImport>.ConvertToUnmanaged(metadata);
        try
        {
            int hr = binder.GetReaderFromStream((nint)nativeMetadata, streamPtr, out ISymUnmanagedReader? reader);
            if (hr < 0 || reader is null)
            {
                return null;
            }

            return new ClassicPdbSymbolFile(reader);
        }
        finally
        {
            ComInterfaceMarshaller<IMetaDataImport>.Free(nativeMetadata);
            Marshal.Release(streamPtr);
        }
    }

    private static string? FindPdbPath(
        ISymbolService symbols,
        IMemoryService memory,
        string moduleName,
        ulong peAddress,
        uint peSize,
        bool isFileLayout)
    {
        try
        {
            using Stream peStream = memory.CreateMemoryStream(peAddress, peSize);
            using PEReader peReader = new(peStream, isFileLayout ? PEStreamOptions.Default : PEStreamOptions.IsLoadedImage);
            foreach (DebugDirectoryEntry entry in peReader.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.CodeView || entry.IsPortableCodeView)
                {
                    continue;
                }

                CodeViewDebugDirectoryData data = peReader.ReadCodeViewDebugDirectoryData(entry);
                string pdbFileName = PathUtilities.GetFileName(data.Path);
                if (string.IsNullOrEmpty(pdbFileName))
                {
                    continue;
                }

                if (PathUtilities.IsSafeAbsoluteLocalPath(moduleName))
                {
                    string? moduleDir = Path.GetDirectoryName(moduleName);
                    if (!string.IsNullOrEmpty(moduleDir))
                    {
                        string localPdb = Path.Combine(moduleDir, pdbFileName);
                        if (File.Exists(localPdb))
                        {
                            return localPdb;
                        }
                    }
                }

                if (symbols.IsSymbolStoreEnabled)
                {
                    SymbolStoreKey? key = PDBFileKeyGenerator.GetKey(pdbFileName, data.Guid, data.Age);
                    if (key is not null)
                    {
                        string? downloaded = symbols.DownloadFile(key.Index, key.FullPathName);
                        if (!string.IsNullOrEmpty(downloaded) && File.Exists(downloaded))
                        {
                            return downloaded;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException)
        {
        }

        return null;
    }

    private static ISymUnmanagedBinder? GetOrCreateBinder(IServiceProvider services)
    {
        if (s_binder is not null)
        {
            return s_binder;
        }

        lock (s_binderLock)
        {
            if (s_binder is not null || s_binderLoadAttempted)
            {
                return s_binder;
            }
            s_binderLoadAttempted = true;

            string? nativeDir = services.GetService<IHostAssetResolver>()?.NativeBinariesDirectory ??
                services.GetService<SOSLibrary.ISOSModule>()?.SOSPath;
            if (string.IsNullOrEmpty(nativeDir))
            {
                return null;
            }

            string? dllName = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "Microsoft.DiaSymReader.Native.amd64.dll",
                Architecture.X86 => "Microsoft.DiaSymReader.Native.x86.dll",
                Architecture.Arm => "Microsoft.DiaSymReader.Native.arm.dll",
                Architecture.Arm64 => "Microsoft.DiaSymReader.Native.arm64.dll",
                _ => null,
            };
            if (dllName is null)
            {
                return null;
            }

            string dllPath = Path.Combine(nativeDir, dllName);
            if (!NativeLibrary.TryLoad(dllPath, out nint library) ||
                !NativeLibrary.TryGetExport(library, "DllGetClassObject", out nint entry))
            {
                return null;
            }

            Guid clsid = s_clsidCorSymBinderSxS;
            Guid iidFactory = typeof(IClassFactory).GUID;
            nint factoryPtr = 0;
            int hr = ((delegate* unmanaged[Stdcall]<Guid*, Guid*, nint*, int>)entry)(&clsid, &iidFactory, &factoryPtr);
            if (hr < 0 || factoryPtr == 0)
            {
                return null;
            }

            IClassFactory? factory;
            try
            {
                factory = ComInterfaceMarshaller<IClassFactory>.ConvertToManaged((void*)factoryPtr);
            }
            finally
            {
                Marshal.Release(factoryPtr);
            }

            if (factory is null)
            {
                return null;
            }

            Guid iidBinder = typeof(ISymUnmanagedBinder).GUID;
            if (factory.CreateInstance(0, in iidBinder, out nint binderPtr) < 0 || binderPtr == 0)
            {
                return null;
            }

            try
            {
                s_binder = ComInterfaceMarshaller<ISymUnmanagedBinder>.ConvertToManaged((void*)binderPtr);
            }
            finally
            {
                Marshal.Release(binderPtr);
            }

            return s_binder;
        }
    }

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateStreamOnFileEx(
        string file,
        uint mode,
        uint attributes,
        [MarshalAs(UnmanagedType.Bool)] bool create,
        nint template,
        out nint stream);

    private sealed class ClassicPdbSymbolFile(ISymUnmanagedReader reader) : ISymbolFile
    {
        public bool GetSourceLineByILOffset(int methodToken, long ilOffset, out int lineNumber, out string fileName)
        {
            lineNumber = 0;
            fileName = string.Empty;
            if (ilOffset < 0 ||
                reader.GetMethod((uint)methodToken, out ISymUnmanagedMethod? method) < 0 || method is null ||
                method.GetSequencePointCount(out uint seqPointCount) < 0 || seqPointCount == 0)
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
                if (document is null)
                {
                    return false;
                }

                Span<char> urlBuffer = stackalloc char[NameCapacity];
                fixed (char* urlPtr = urlBuffer)
                {
                    if (document.GetURL((uint)urlBuffer.Length, out uint urlLen, urlPtr) < 0 || urlLen == 0)
                    {
                        return false;
                    }
                    ReadOnlySpan<char> span = urlBuffer[..(int)Math.Min(urlLen, (uint)urlBuffer.Length)];
                    int nul = span.IndexOf('\0');
                    fileName = (nul >= 0 ? span[..nul] : span).ToString();
                    lineNumber = (int)lines[bestSoFar];
                    return lineNumber != 0;
                }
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

        public bool GetLocalVariableByIndex(int methodToken, int localIndex, out string localVarName)
        {
            localVarName = string.Empty;
            if (reader.GetMethod((uint)methodToken, out ISymUnmanagedMethod? method) < 0 || method is null ||
                method.GetRootScope(out ISymUnmanagedScope? rootScope) < 0 || rootScope is null)
            {
                return false;
            }

            return TryFindLocalInScope(rootScope, (uint)localIndex, out localVarName);
        }

        public bool ResolveSequencePoint(string filePath, int lineNumber, out int methodToken, out int ilOffset)
        {
            methodToken = 0;
            ilOffset = 0;
            return false;
        }

        private static bool TryFindLocalInScope(ISymUnmanagedScope scope, uint localIndex, out string localVarName)
        {
            localVarName = string.Empty;

            if (scope.GetLocals(0, out uint numVars, null) >= 0 && numVars > 0)
            {
                nint[] rawLocals = new nint[numVars];
                fixed (nint* ptr = rawLocals)
                {
                    if (scope.GetLocals(numVars, out numVars, ptr) >= 0)
                    {
                        for (uint i = 0; i < numVars; i++)
                        {
                            nint raw = rawLocals[i];
                            if (raw == 0)
                            {
                                continue;
                            }

                            ISymUnmanagedVariable? variable;
                            try
                            {
                                variable = ComInterfaceMarshaller<ISymUnmanagedVariable>.ConvertToManaged((void*)raw);
                            }
                            finally
                            {
                                Marshal.Release(raw);
                            }

                            if (variable is not null &&
                                variable.GetAddressField1(out uint slot) >= 0 &&
                                slot == localIndex &&
                                TryReadVariableName(variable, out localVarName))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            if (scope.GetChildren(0, out uint numChildren, null) >= 0 && numChildren > 0)
            {
                nint[] rawChildren = new nint[numChildren];
                fixed (nint* ptr = rawChildren)
                {
                    if (scope.GetChildren(numChildren, out numChildren, ptr) >= 0)
                    {
                        List<ISymUnmanagedScope> children = new((int)numChildren);
                        for (uint i = 0; i < numChildren; i++)
                        {
                            nint raw = rawChildren[i];
                            if (raw == 0)
                            {
                                continue;
                            }
                            try
                            {
                                ISymUnmanagedScope? child = ComInterfaceMarshaller<ISymUnmanagedScope>.ConvertToManaged((void*)raw);
                                if (child is not null)
                                {
                                    children.Add(child);
                                }
                            }
                            finally
                            {
                                Marshal.Release(raw);
                            }
                        }

                        foreach (ISymUnmanagedScope child in children)
                        {
                            if (TryFindLocalInScope(child, localIndex, out localVarName))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static bool TryReadVariableName(ISymUnmanagedVariable variable, out string localVarName)
        {
            localVarName = string.Empty;
            Span<char> nameBuffer = stackalloc char[NameCapacity];
            fixed (char* namePtr = nameBuffer)
            {
                if (variable.GetName((uint)nameBuffer.Length, out uint nameLen, namePtr) >= 0 && nameLen > 0)
                {
                    ReadOnlySpan<char> span = nameBuffer[..(int)Math.Min(nameLen, (uint)nameBuffer.Length)];
                    int nul = span.IndexOf('\0');
                    localVarName = (nul >= 0 ? span[..nul] : span).ToString();
                    return true;
                }
            }
            return false;
        }
    }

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
    internal partial interface ISymUnmanagedBinder
    {
        [PreserveSig]
        int GetReaderForFile(nint importer, char* fileName, char* searchPath, out ISymUnmanagedReader? pRetVal);

        [PreserveSig]
        int GetReaderFromStream(nint importer, nint pstream, out ISymUnmanagedReader? pRetVal);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("B4CE6286-2A6B-3712-A3B7-1EE1DAD467B5")]
    internal partial interface ISymUnmanagedReader
    {
        [PreserveSig]
        int GetDocument(char* url, Guid language, Guid languageVendor, Guid documentType, out nint pRetVal);

        [PreserveSig]
        int GetDocuments(uint cDocs, out uint pcDocs, nint* pDocs);

        [PreserveSig]
        int GetUserEntryPoint(out uint pToken);

        [PreserveSig]
        int GetMethod(uint token, out ISymUnmanagedMethod? pRetVal);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("40DE4037-7C81-3E1E-B022-AE1ABFF2CA08")]
    internal partial interface ISymUnmanagedDocument
    {
        [PreserveSig]
        int GetURL(uint cchUrl, out uint pcchUrl, char* szUrl);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("B62B923C-B500-3158-A543-24F307A8B7E1")]
    internal partial interface ISymUnmanagedMethod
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
        int GetOffset(nint document, uint line, uint column, out uint pRetVal);

        [PreserveSig]
        int GetRanges(nint document, uint line, uint column, uint cRanges, out uint pcRanges, uint* ranges);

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
    internal partial interface ISymUnmanagedScope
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
    internal partial interface ISymUnmanagedVariable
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
}
