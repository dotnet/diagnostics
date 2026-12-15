// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Collections.Generic;
using Microsoft.Diagnostics.Clrma;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.ExtensionCommands;

namespace SOS.Extensions.NativeAot;

internal static partial class SosModules
{
    internal static partial IEnumerable<IDiagnosticsModule> GetAdditionalModules() =>
        [new AnalysisModule(), new ClrmaModule()];
}
