// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Runtime.InteropServices;

internal sealed class ComWrapperTest
{
    [ComVisible(true)]
    public sealed class BuiltInCcwObject
    {
    }

    [ComImport, Guid("00000146-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalInterfaceTable
    {
        uint RegisterInterfaceInGlobal(IntPtr unknown, ref Guid iid);
        void RevokeInterfaceFromGlobal(uint cookie);
    }

    private object _builtInRcw;
#if !NETFRAMEWORK
    private object _customRcw;

    private sealed class CustomCcwObject
    {
    }

    private sealed class CustomRcwObject
    {
    }

    private sealed class TestComWrappers : ComWrappers
    {
        protected override unsafe ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
        {
            count = 0;
            return null;
        }

        protected override object CreateObject(IntPtr externalComObject, CreateObjectFlags flags) => new CustomRcwObject();

        protected override void ReleaseObjects(IEnumerable objects) => throw new NotSupportedException();
    }
#endif

    private static void Main()
    {
        ComWrapperTest fixture = new();
#if NETFRAMEWORK
        fixture.CreateBuiltInWrappers();
#else
        IntPtr builtInRcwIdentity = OperatingSystem.IsWindows() ? fixture.CreateBuiltInWrappers() : IntPtr.Zero;
        TestComWrappers wrappers = new();
        IntPtr customCcw = wrappers.GetOrCreateComInterfaceForObject(new CustomCcwObject(), CreateComInterfaceFlags.None);
        // Without Unwrap, ComWrappers creates an RCW even for a pointer from a managed CCW.
        IntPtr identity = builtInRcwIdentity != IntPtr.Zero ? builtInRcwIdentity : customCcw;
        fixture._customRcw = wrappers.GetOrCreateObjectForComInstance(identity, CreateObjectFlags.None);
        if (builtInRcwIdentity != IntPtr.Zero)
        {
            Marshal.Release(builtInRcwIdentity);
        }
#endif
        try
        {
            throw new InvalidOperationException("COM wrapper test complete");
        }
        finally
        {
#if !NETFRAMEWORK
            GC.KeepAlive(wrappers);
#endif
            GC.KeepAlive(fixture);
        }
    }

#if NETFRAMEWORK
    private void CreateBuiltInWrappers()
#else
    private IntPtr CreateBuiltInWrappers()
#endif
    {
        // Keep the CCW references until the debugger captures the terminating process.
        IntPtr builtInCcw = Marshal.GetIUnknownForObject(new BuiltInCcwObject());
        Guid globalInterfaceTable = new("00000323-0000-0000-C000-000000000046");
        _builtInRcw = Activator.CreateInstance(Type.GetTypeFromCLSID(globalInterfaceTable, throwOnError: true));
        IGlobalInterfaceTable table = (IGlobalInterfaceTable)_builtInRcw;
        Guid unknownInterface = new("00000000-0000-0000-C000-000000000046");
        uint cookie = table.RegisterInterfaceInGlobal(builtInCcw, ref unknownInterface);
        table.RevokeInterfaceFromGlobal(cookie);

#if !NETFRAMEWORK
        return Marshal.GetIUnknownForObject(_builtInRcw);
#endif
    }
}
