// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal static class LegacyExceptionDataReader
    {
        internal static ExceptionData Read(ISOSDacInterface dac, IMemoryService memory, ulong address, ClrDataAddress exceptionTable)
        {
            // Read only fields declared by System.Exception, not fields hidden by a derived type.
            return new ExceptionData(
                ReadReference("_message"), ReadReference("_innerException"), ReadReference("_stackTrace"),
                ReadReference("_stackTraceString"), ReadInt32("_HResult"), ReadInt32("_xcode"));

            bool FindField(string name, out ulong field) =>
                dac.TryGetInstanceFieldAddress(memory, address, exceptionTable, name, out field, searchParents: false);

            ClrDataAddress? ReadReference(string name) =>
                FindField(name, out ulong field) && memory.ReadPointer(field, out ulong value)
                    ? ToClrDataAddress(value, memory.PointerSize) : null;

            int? ReadInt32(string name) =>
                FindField(name, out ulong field) && memory.ReadDword(field, out uint value) ? unchecked((int)value) : null;
        }
    }
}
