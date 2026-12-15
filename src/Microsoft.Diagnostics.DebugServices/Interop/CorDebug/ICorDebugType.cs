// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Contracts;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAF5-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugClass
    {
        [PreserveSig]
        int GetModule(out ICorDebugModule pModule);

        [PreserveSig]
        int GetToken(out uint pTypeDef);

        [PreserveSig]
        int GetStaticFieldValue(uint fieldDef, ICorDebugFrame pFrame, out ICorDebugValue ppValue);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("B008EA8D-7AB1-43f7-BB20-FBB5A04038AE")]
    public partial interface ICorDebugClass2
    {
        [PreserveSig]
        int GetParameterizedType(
            CorElementType elementType,
            uint nTypeArgs,
            [MarshalUsing(CountElementName = nameof(nTypeArgs))] ICorDebugType[] ppTypeArgs,
            out ICorDebugType ppType);

        [PreserveSig]
        int SetJMCStatus(int bIsJustMyCode);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAF3-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugFunction
    {
        [PreserveSig]
        int GetModule(out ICorDebugModule ppModule);

        [PreserveSig]
        int GetClass(out ICorDebugClass ppClass);

        [PreserveSig]
        int GetToken(out uint pMethodDef);

        [PreserveSig]
        int GetILCode(out nint ppCode);

        [PreserveSig]
        int GetNativeCode(out nint ppCode);

        [PreserveSig]
        int CreateBreakpoint(out nint ppBreakpoint);

        [PreserveSig]
        int GetLocalVarSigToken(out uint pmdSig);

        [PreserveSig]
        int GetCurrentVersionNumber(out uint pnCurrentVersion);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("D613F0BB-ACE1-4c19-BD72-E4C08D5DA7F5")]
    public partial interface ICorDebugType
    {
        [PreserveSig]
        int GetType(out CorElementType ty);

        [PreserveSig]
        int GetClass(out ICorDebugClass ppClass);

        [PreserveSig]
        int EnumerateTypeParameters(out ICorDebugTypeEnum ppTyParEnum);

        [PreserveSig]
        int GetFirstTypeParameter(out ICorDebugType value);

        [PreserveSig]
        int GetBase(out ICorDebugType pBase);

        [PreserveSig]
        int GetStaticFieldValue(uint fieldDef, ICorDebugFrame pFrame, out ICorDebugValue ppValue);

        [PreserveSig]
        int GetRank(out uint pnRank);
    }
}
