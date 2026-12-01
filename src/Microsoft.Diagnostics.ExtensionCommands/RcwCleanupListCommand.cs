// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using BOOL = Microsoft.Diagnostics.DataContractReader.Legacy.Interop.BOOL;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "rcwcleanuplist", Help = "Displays runtime callable wrappers awaiting cleanup on Windows targets.")]
    public sealed class RcwCleanupListCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory)
        : SosDacCommandBase(services, runtime)
    {
        [Argument<string[]>(Name = "address", Help = "Cleanup list address in hexadecimal or as a debugger expression. Defaults to the runtime's cleanup list.")]
        public string[] Address { get; set; }

        public override unsafe void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (target.OperatingSystem != OSPlatform.Windows)
            {
                WriteLine("This command is only supported for Windows targets");
                return;
            }

            ulong address = 0;
            if (Address is { Length: > 0 })
            {
                string expression = string.Join(" ", Address);
                if (!TryParseAddressOrExpression(expression, out address) || AsTargetAddress(address) == 0)
                {
                    WriteLine($"Invalid parameter {expression}");
                    return;
                }
            }

            CleanupList list = new(Console.CancellationToken);
            GCHandle handle = GCHandle.Alloc(list);
            int hr;
            try
            {
                // TODO: Fix cDAC's Windows x86 callback invocation in dotnet/runtime.
                // The native DAC uses cdecl for VISITRCWFORCLEANUP, but cDAC's plain unmanaged
                // function pointer defaults to stdcall on Windows x86. This cast does not adapt the ABI.
                delegate* unmanaged[Cdecl]<ulong, ulong, ulong, BOOL, void*, BOOL> callback = &CollectEntry;
                hr = Dac.TraverseRCWCleanupList(AsDacAddress(address),
                    (delegate* unmanaged<ulong, ulong, ulong, BOOL, void*, BOOL>)callback, (void*)GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
            if (list.Error is not null)
            {
                ExceptionDispatchInfo.Throw(list.Error);
            }
            list.Cancellation.ThrowIfCancellationRequested();

            int pointerSize = memory.PointerSize;
            int width = pointerSize * 2;
            int freeThreaded = 0;
            int mta = 0;
            int sta = 0;
            if (list.Entries.Count != 0)
            {
                WriteLine("RuntimeCallableWrappers (RCW) to be cleaned:");
                WriteLine($"{"RCW".PadLeft(width)} {"CONTEXT".PadLeft(width)} {"THREAD".PadLeft(width)} Apartment");
            }
            foreach (CleanupEntry entry in list.Entries)
            {
                list.Cancellation.ThrowIfCancellationRequested();
                string apartment;
                if (entry.IsFreeThreaded)
                {
                    apartment = "(FreeThreaded)";
                    freeThreaded++;
                }
                else if (entry.Thread == 0)
                {
                    apartment = "(MTA)";
                    mta++;
                }
                else
                {
                    apartment = "(STA)";
                    sta++;
                }
                WriteLine($"{Pointer(entry.Rcw)} {Pointer(entry.Context)} {Pointer(entry.Thread)} {apartment,9}");
            }

            if (hr >= 0)
            {
                WriteLine($"Free-Threaded Interfaces to be released: {freeThreaded}");
                WriteLine($"MTA Interfaces to be released: {mta}");
                WriteLine($"STA Interfaces to be released: {sta}");
            }
            else
            {
                WriteLine("An error occurred while traversing the cleanup list.");
            }

            string Pointer(ulong value) => DacCommandHelpers.FormatDacAddress(value, pointerSize, upperCase: true);
        }

        private readonly record struct CleanupEntry(ulong Rcw, ulong Context, ulong Thread, bool IsFreeThreaded);

        private sealed class CleanupList(CancellationToken cancellation)
        {
            public readonly CancellationToken Cancellation = cancellation;
            public readonly List<CleanupEntry> Entries = new();
            public Exception Error;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe BOOL CollectEntry(ulong rcw, ulong context, ulong thread, BOOL isFreeThreaded, void* token)
        {
            CleanupList list = (CleanupList)GCHandle.FromIntPtr((nint)token).Target;
            if (list.Error is not null || list.Cancellation.IsCancellationRequested)
            {
                return BOOL.FALSE;
            }
            try
            {
                list.Entries.Add(new(rcw, context, thread, isFreeThreaded != BOOL.FALSE));
                return BOOL.TRUE;
            }
            catch (Exception ex)
            {
                // A managed exception cannot escape the native traversal callback.
                list.Error = ex;
                return BOOL.FALSE;
            }
        }
    }
}
