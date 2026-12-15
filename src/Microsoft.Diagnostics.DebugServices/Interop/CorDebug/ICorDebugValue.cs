// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Contracts;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAF7-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugValue
    {
        [PreserveSig]
        int GetType(out CorElementType pType);

        [PreserveSig]
        int GetSize(out uint pSize);

        [PreserveSig]
        int GetAddress(out ulong pAddress);

        [PreserveSig]
        int CreateBreakpoint(out nint ppBreakpoint);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("5E0B54E7-D88A-4626-9420-A691E0A78B49")]
    public partial interface ICorDebugValue2
    {
        [PreserveSig]
        int GetExactType(out ICorDebugType ppType);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAFA-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugHeapValue : ICorDebugValue
    {
        [PreserveSig]
        int IsValid(out int pbValid);

        [PreserveSig]
        int CreateRelocBreakpoint(out nint ppBreakpoint);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAF8-8A68-11d2-983C-0000F808342D")]
    public unsafe partial interface ICorDebugGenericValue : ICorDebugValue
    {
        [PreserveSig]
        int GetValue(void* pTo);

        [PreserveSig]
        int SetValue(void* pFrom);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAF9-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugReferenceValue : ICorDebugValue
    {
        [PreserveSig]
        int IsNull(out int pbNull);

        [PreserveSig]
        int GetValue(out ulong pValue);

        [PreserveSig]
        int SetValue(ulong value);

        [PreserveSig]
        int Dereference(out ICorDebugValue ppValue);

        [PreserveSig]
        int DereferenceStrong(out ICorDebugValue ppValue);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("18AD3D6E-B7D2-11d2-BD04-0000F80849BD")]
    public partial interface ICorDebugObjectValue : ICorDebugValue
    {
        [PreserveSig]
        int GetClass(out ICorDebugClass ppClass);

        [PreserveSig]
        int GetFieldValue(ICorDebugClass pClass, uint fieldDef, out ICorDebugValue ppValue);

        [PreserveSig]
        int GetVirtualMethod(uint memberRef, out ICorDebugFunction ppFunction);

        [PreserveSig]
        int GetContext(out nint ppContext);

        [PreserveSig]
        int IsValueClass(out int pbIsValueClass);

        [PreserveSig]
        int GetManagedCopy(out nint ppObject);

        [PreserveSig]
        int SetFromManagedCopy(nint pObject);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAFC-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugBoxValue : ICorDebugHeapValue
    {
        [PreserveSig]
        int GetObject(out ICorDebugObjectValue ppObject);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAFD-8A68-11d2-983C-0000F808342D")]
    public unsafe partial interface ICorDebugStringValue : ICorDebugHeapValue
    {
        [PreserveSig]
        int GetLength(out uint pcchString);

        [PreserveSig]
        int GetString(uint cchString, out uint pcchString, char* szString);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("0405B0DF-A660-11d2-BD02-0000F80849BD")]
    public unsafe partial interface ICorDebugArrayValue : ICorDebugHeapValue
    {
        [PreserveSig]
        int GetElementType(out CorElementType pType);

        [PreserveSig]
        int GetRank(out uint pnRank);

        [PreserveSig]
        int GetCount(out uint pnCount);

        [PreserveSig]
        int GetDimensions(uint cdim, uint* dims);

        [PreserveSig]
        int HasBaseIndicies(out int pbHasBaseIndicies);

        [PreserveSig]
        int GetBaseIndicies(uint cdim, uint* indices);

        [PreserveSig]
        int GetElement(uint cdim, uint* indices, out ICorDebugValue ppValue);

        [PreserveSig]
        int GetElementAtPosition(uint nPosition, out ICorDebugValue ppValue);
    }
}
