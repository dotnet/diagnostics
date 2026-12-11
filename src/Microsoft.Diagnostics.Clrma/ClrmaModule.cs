// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.Clrma.Commands;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.Clrma;

/// <summary>
/// Registers CLR Managed Analysis (CLRMA) services and commands.
/// </summary>
public sealed class ClrmaModule : IDiagnosticsModule
{
    public void RegisterServices(IServiceRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.AddService<ClrmaConfiguration>(ServiceScope.Global);
    }

    public void RegisterCommands(ICommandService commandService)
    {
        ArgumentNullException.ThrowIfNull(commandService);

        commandService.AddCommands<ClrmaCommand>();
        commandService.AddCommands<ClrmaConfigCommand>();
    }
}
