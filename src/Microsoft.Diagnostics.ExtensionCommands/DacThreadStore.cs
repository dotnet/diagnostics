// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Collections.Generic;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class DacThreadStore(ISOSDacInterface dac, IMemoryService memory, CancellationToken cancellationToken)
    {
        internal unsafe DacpThreadStoreData Read()
        {
            DacpThreadStoreData store = default;
            if (dac.GetThreadStoreData(&store) != 0)
            {
                throw new DiagnosticsException("Failed to request ThreadStore");
            }
            return store;
        }

        internal IEnumerable<(ClrDataAddress Address, DacpThreadData Thread)> Enumerate(ClrDataAddress address)
        {
            HashSet<ClrDataAddress> seen = new();
            while (address != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add(address))
                {
                    throw new DiagnosticsException($"Cycle in the managed thread store at {address:x}");
                }
                DacpThreadData thread = ReadThread(address);
                yield return (address, thread);
                address = thread.nextThread;
            }
        }

        internal ulong ReadLastException(DacpThreadData thread)
        {
            ulong handle = ToTargetAddress(thread.lastThrownObjectHandle, memory.PointerSize);
            return handle != 0 && memory.ReadPointer(handle, out ulong address) ? address : 0;
        }

        private unsafe DacpThreadData ReadThread(ClrDataAddress address)
        {
            DacpThreadData thread = default;
            if (dac.GetThreadData(address, &thread) != 0)
            {
                throw new DiagnosticsException($"Failed to request Thread at {DacCommandHelpers.FormatDacAddress(address, memory.PointerSize)}");
            }
            return thread;
        }
    }
}
