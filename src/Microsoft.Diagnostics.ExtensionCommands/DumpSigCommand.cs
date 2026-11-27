// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumpsig", Help = "Dumps the signature of a method or field.")]
    public sealed class DumpSigCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host)
        : SosSignatureCommandBase(services, runtime, memory, host)
    {
        public override void Invoke() => WriteSignature("dumpsig", singleElement: false);
    }
}
