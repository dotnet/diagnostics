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
using Microsoft.Diagnostics.DebugServices.Interop.SymUnmanaged;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

/// <summary>
/// Reads Classic Windows (MSF) PDBs on Windows via the bundled Microsoft.DiaSymReader.Native DLL,
/// locating PDB files exclusively through <see cref="ISymbolService"/> and safe local module paths.
/// </summary>
public static unsafe partial class ClassicPdbReader
{
    private const uint StgmRead = 0x00000000;
    private const uint StgmShareDenyWrite = 0x00000020;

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
                services.GetService<ISOSModule>()?.SOSPath;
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
            if (reader.TryGetMethod((uint)methodToken, out ISymUnmanagedMethod? method))
            {
                return method.TryGetSourceLine(ilOffset, out lineNumber, out fileName);
            }

            lineNumber = 0;
            fileName = string.Empty;
            return false;
        }

        public bool GetLocalVariableByIndex(int methodToken, int localIndex, out string localVarName)
        {
            if (reader.TryGetMethod((uint)methodToken, out ISymUnmanagedMethod? method) &&
                method.TryGetRootScope(out ISymUnmanagedScope? rootScope))
            {
                return TryFindLocalInScope(rootScope, (uint)localIndex, out localVarName);
            }

            localVarName = string.Empty;
            return false;
        }

        public bool ResolveSequencePoint(string filePath, int lineNumber, out int methodToken, out int ilOffset)
        {
            methodToken = 0;
            ilOffset = 0;

            if (string.IsNullOrEmpty(filePath) || lineNumber <= 0)
            {
                return false;
            }

            foreach (ISymUnmanagedDocument doc in reader.GetDocuments())
            {
                string? url = doc.GetUrl();
                if (string.IsNullOrEmpty(url) || !IsMatchingDocumentPath(url, filePath))
                {
                    continue;
                }

                if (!doc.TryFindClosestLine((uint)lineNumber, out uint closestLine))
                {
                    continue;
                }

                if (!reader.TryGetMethodFromDocumentPosition(doc, closestLine, 0, out ISymUnmanagedMethod? method))
                {
                    return false;
                }

                if (!method.TryGetToken(out uint token) || !method.TryGetOffset(doc, closestLine, 0, out uint offset))
                {
                    return false;
                }

                methodToken = (int)token;
                ilOffset = (int)offset;
                return true;
            }

            return false;
        }

        private static bool IsMatchingDocumentPath(string url, string filePath)
        {
            if (url.Length == filePath.Length)
            {
                return url.Equals(filePath, StringComparison.OrdinalIgnoreCase);
            }

            if (url.Length > filePath.Length)
            {
                char separator = url[url.Length - filePath.Length - 1];
                if (separator != '\\' && separator != '/')
                {
                    return false;
                }
                return url.AsSpan(url.Length - filePath.Length).Equals(filePath.AsSpan(), StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private static bool TryFindLocalInScope(ISymUnmanagedScope scope, uint localIndex, out string localVarName)
        {
            foreach (ISymUnmanagedVariable variable in scope.GetLocals())
            {
                if (variable.TryGetSlot(out uint slot) && slot == localIndex)
                {
                    string? name = variable.GetName();
                    if (!string.IsNullOrEmpty(name))
                    {
                        localVarName = name;
                        return true;
                    }
                }
            }

            foreach (ISymUnmanagedScope child in scope.GetChildren())
            {
                if (TryFindLocalInScope(child, localIndex, out localVarName))
                {
                    return true;
                }
            }

            localVarName = string.Empty;
            return false;
        }
    }
}
