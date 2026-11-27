// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumpsigelem", Help = "Dumps a single element of a signature object.")]
    public sealed class DumpSigElemCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host)
        : SosSignatureCommandBase(services, runtime, memory, host)
    {
        public override void Invoke() => WriteSignature("dumpsigelem", singleElement: true);
    }
}
