// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace SOS.Hosting.Interop
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("012F32F0-33BA-4E8E-BC01-037D382D8A5E")]
    public partial interface INativeLldbServices2
    {
        // ILLDBServices2 slots numbered including IUnknown.
        [PreserveSig] int Reserved03();
        [PreserveSig] int Reserved04();
        [PreserveSig] int Reserved05();
        [PreserveSig] int Reserved06();
        [PreserveSig] int SetRuntimeLoadedCallback(IntPtr callback);
    }
}
