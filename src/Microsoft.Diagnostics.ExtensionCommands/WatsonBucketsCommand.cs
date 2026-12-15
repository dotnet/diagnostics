// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "watsonbuckets", Help = "Displays the Watson buckets.")]
public sealed class WatsonBucketsCommand(
    IServiceProvider services,
    RuntimeWrapper runtime,
    ITarget target,
    IMemoryService memory,
    IContextService context)
    : SosDacCommandBase(services, runtime)
{
    private const int BucketParamChars = 255; // DW_MAX_BUCKETPARAM_CWC in msodw.h

    [InlineArray(BucketParamChars)]
    private struct BucketParam
    {
        private char _element0;
    }

    [InlineArray(10)]
    private struct BucketParamArray
    {
        private BucketParam _element0;
    }

    // Matches GenericModeBlock in msodw.h (#pragma pack(4))
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct GenericModeBlock
    {
        public int FInited;
        public BucketParam EventTypeName;
        public BucketParamArray Params;
    }

    public override unsafe void Invoke()
    {
        if (target.OperatingSystem != OSPlatform.Windows)
        {
            WriteLine("Command is only supported on Windows targets.");
            return;
        }

        if (WarnIfMinidumpSafeMode())
        {
            return;
        }

        IThread? current = context.GetCurrentThread();
        ClrDataAddress threadAddr = 0;
        if (current is not null)
        {
            DacThreadStore threads = new(Dac, memory, Console.CancellationToken);
            foreach ((ClrDataAddress address, DacpThreadData thread) in threads.Enumerate(threads.Read().firstThread))
            {
                if (thread.osThreadId == current.ThreadId)
                {
                    threadAddr = address;
                    break;
                }
            }
        }
        if (threadAddr == 0)
        {
            WriteLine("The current thread is unmanaged");
            return;
        }

        GenericModeBlock gmb = default;
        if (Dac.GetClrWatsonBuckets(threadAddr, &gmb) != 0)
        {
            WriteLine("Can't get Watson Buckets");
            return;
        }

        WriteLine("Watson Bucket parameters:");
        for (int i = 0; i < 9; i++)
        {
            WriteLine($"b{i + 1}: {ReadNullTerminatedString(gmb.Params[i])}");
        }
    }
}
