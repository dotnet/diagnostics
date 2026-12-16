// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "comstate", Help = "Lists the COM apartment model for each thread.")]
    public sealed class ComStateCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory, IThreadService threads)
        : SosDacCommandBase(services, runtime)
    {
        public override void Invoke()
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

            bool is64Bit = memory.PointerSize == 8;
            string pointerFormat = is64Bit ? "X16" : "X8";
            WriteLine(is64Bit
                ? "      ID             TEB  APT    APTId CallerTID          Context"
                : "     ID     TEB   APT    APTId CallerTID Context");
            foreach (IThread thread in threads.EnumerateThreads())
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                ulong teb = thread.GetThreadTeb();
                string row = $"{thread.ThreadIndex,3} {thread.ThreadId,4:x} {AsTargetAddress(teb).ToString(pointerFormat)}";
                if (ComThreadState.Read(memory, teb) is ComThreadState state)
                {
                    (uint apartmentId, uint callerThreadId, ulong context) = state.ReadDetails(memory);
                    WriteLine($"{row} {state.Apartment} {apartmentId,8:x}  {callerThreadId,8:x} {context.ToString(pointerFormat)}");
                }
                else
                {
                    WriteLine($"{row} Ukn");
                }
            }
        }
    }
}
