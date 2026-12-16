// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Diagnostics.DebugServices;

namespace SOS.Extensions.NativeAot;

internal static partial class SosModules
{
    internal static partial IEnumerable<IDiagnosticsModule> GetAdditionalModules() =>
        Array.Empty<IDiagnosticsModule>();
}
