// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal readonly record struct ExceptionData(
        ClrDataAddress? Message, ClrDataAddress? InnerException, ClrDataAddress? StackTrace,
        ClrDataAddress? StackTraceString, int? HResult, int? XCode)
    {
        internal ExceptionData(DacpExceptionObjectData data)
            : this(data.Message, data.InnerException, data.StackTrace, data.StackTraceString, data.HResult, data.XCode)
        {
        }
    }
}
