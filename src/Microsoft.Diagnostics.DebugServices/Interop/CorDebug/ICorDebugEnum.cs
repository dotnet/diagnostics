// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCB01-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugEnum
    {
        [PreserveSig]
        int Skip(uint celt);

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int Clone(out ICorDebugEnum ppEnum);

        [PreserveSig]
        int GetCount(out uint pcelt);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("63ca1b24-4359-4883-bd57-13f815f58744")]
    public partial interface ICorDebugAppDomainEnum : ICorDebugEnum
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalUsing(CountElementName = nameof(celt))] ICorDebugAppDomain[] values, out uint pceltFetched);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("4a2a1ec9-85ec-4bfb-9f15-a89fdfe0fe83")]
    public partial interface ICorDebugAssemblyEnum : ICorDebugEnum
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalUsing(CountElementName = nameof(celt))] ICorDebugAssembly[] values, out uint pceltFetched);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCB09-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugModuleEnum : ICorDebugEnum
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalUsing(CountElementName = nameof(celt))] ICorDebugModule[] modules, out uint pceltFetched);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("10F27499-9DF2-43ce-8333-A321D7C99CB4")]
    public partial interface ICorDebugTypeEnum : ICorDebugEnum
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalUsing(CountElementName = nameof(celt))] ICorDebugType[] values, out uint pceltFetched);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCB0A-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugValueEnum : ICorDebugEnum
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalUsing(CountElementName = nameof(celt))] ICorDebugValue[] values, out uint pceltFetched);
    }
}
