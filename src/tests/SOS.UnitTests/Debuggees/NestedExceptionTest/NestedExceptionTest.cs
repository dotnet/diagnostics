// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;

namespace NestedExceptionTest
{
    public class Program
    {
        public static void Main(string[] args)
        {
            Console.WriteLine("Hello World!");

            try 
            {
                throw new FormatException("Bad format exception, inner");
            }
            catch (Exception ex)
            {
                throw CreateOuterException(ex);
            }
        }

        private static ComExposedException s_comException;

        private static InvalidOperationException CreateOuterException(Exception inner)
        {
            InvalidOperationException exception = new InvalidOperationException("Invalid operation exception, outer", inner);
#if NETFRAMEWORK
            CreateSecurityException();
#endif
            CreateComReferenceOnWindows();
            return exception;
        }

        private static void CreateComReferenceOnWindows()
        {
#if !NETFRAMEWORK
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
#endif
            // Keep a separate COM-exposed exception alive until the crash dump is captured so the
            // thrown outer exception stays unaffected on minidump cDAC runs.
            s_comException = new ComExposedException("COM-exposed exception");
            _ = System.Runtime.InteropServices.Marshal.GetIUnknownForObject(s_comException);
        }

        private sealed class ComExposedException : InvalidOperationException
        {
            public ComExposedException(string message)
                : base(message)
            {
            }
        }

#if NETFRAMEWORK
        private static System.Security.SecurityException s_securityException;

        private static void CreateSecurityException()
        {
            System.Security.PermissionSet permissions = new(System.Security.Permissions.PermissionState.None);
            permissions.AddPermission(new System.Security.Permissions.SecurityPermission(System.Security.Permissions.SecurityPermissionFlag.Execution));
            permissions.AddPermission(new System.Security.Permissions.ReflectionPermission(System.Security.Permissions.ReflectionPermissionFlag.MemberAccess));
            AppDomain sandbox = AppDomain.CreateDomain("PermissionDemand", null,
                new AppDomainSetup { ApplicationBase = AppDomain.CurrentDomain.BaseDirectory }, permissions);
            sandbox.DoCallBack(CaptureSecurityException);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void CaptureSecurityException()
        {
            try
            {
                DemandUnmanagedCode();
            }
            catch (System.Security.SecurityException exception)
            {
                // Keep the original exception in the dump without serializing it across AppDomains.
                s_securityException = exception;
                return;
            }
            throw new InvalidOperationException("The unmanaged-code permission demand should have failed.");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void DemandUnmanagedCode() =>
            new System.Security.Permissions.SecurityPermission(System.Security.Permissions.SecurityPermissionFlag.UnmanagedCode).Demand();
#endif
    }
}
