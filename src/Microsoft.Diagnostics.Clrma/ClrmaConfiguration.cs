// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.Clrma;

/// <summary>
/// Session-wide CLRMA provider configuration toggled by <c>clrmaconfig</c>.
/// </summary>
public sealed class ClrmaConfiguration
{
    public bool LoggingEnabled { get; set; } = true;

    public bool DacClrmaEnabled { get; set; } = true;

    public bool CrashInfoClrmaEnabled { get; set; } = true;

    public ModuleEnumerationScheme ModuleEnumerationScheme { get; set; } = ModuleEnumerationScheme.EntryPointAndEntryPointDllModule;
}
