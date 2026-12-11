// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.Clrma.Commands;

[Command(Name = "clrmaconfig", Help = "Configures CLRMA (CLR Managed Analysis) provider flags.")]
public sealed class ClrmaConfigCommand(IServiceProvider services, ClrmaConfiguration config) : CommandBase(services)
{
    [Option<bool>(Name = "-enable", Help = "Enable specified CLRMA flags.")]
    public bool Enable { get; set; }

    [Option<bool>(Name = "-disable", Help = "Disable specified CLRMA flags.")]
    public bool Disable { get; set; }

    [Option<bool>(Name = "-dac", Help = "Target direct DAC CLRMA provider.")]
    public bool Dac { get; set; }

    [Option<bool>(Name = "-managed", Help = "Target CrashInfo CLRMA provider.")]
    public bool CrashInfo { get; set; }

    [Option<bool>(Name = "-logging", Help = "Target CLRMA diagnostic logging.")]
    public bool Logging { get; set; }

    [Option<int?>(Name = "-enumScheme", Help = "Module enumeration scheme: 0=None, 1=EntryPoint, 2=EntryPointAndDll, 3=All.")]
    public int? EnumScheme { get; set; }

    public override void Invoke()
    {
        if (Enable)
        {
            if (Dac)
            {
                config.DacClrmaEnabled = true;
            }
            if (CrashInfo)
            {
                config.CrashInfoClrmaEnabled = true;
            }
            if (Logging)
            {
                config.LoggingEnabled = true;
            }
        }
        else if (Disable)
        {
            if (Dac)
            {
                config.DacClrmaEnabled = false;
            }
            if (CrashInfo)
            {
                config.CrashInfoClrmaEnabled = false;
            }
            if (Logging)
            {
                config.LoggingEnabled = false;
            }
        }

        if (EnumScheme.HasValue)
        {
            config.ModuleEnumerationScheme = EnumScheme.Value switch
            {
                1 => ModuleEnumerationScheme.EntryPointModule,
                2 => ModuleEnumerationScheme.EntryPointAndEntryPointDllModule,
                3 => ModuleEnumerationScheme.All,
                _ => ModuleEnumerationScheme.None,
            };
        }

        WriteLine($"CLRMA logging:              {(config.LoggingEnabled ? "enabled (disable with '-disable -logging')" : "disabled (enable with '-enable -logging')")}");
        WriteLine($"CLRMA direct DAC support:   {(config.DacClrmaEnabled ? "enabled (disable with '-disable -dac')" : "disabled (enable with '-enable -dac')")}");
        WriteLine($"CLRMA crashinfo support:    {(config.CrashInfoClrmaEnabled ? "enabled (disable with '-disable -managed')" : "disabled (enable with '-enable -managed')")}");
        WriteLine($"CLRMA module enumeration:   {config.ModuleEnumerationScheme switch
        {
            ModuleEnumerationScheme.EntryPointModule => "Search for crashinfo on EntryPoint module (-enumScheme 1)",
            ModuleEnumerationScheme.EntryPointAndEntryPointDllModule => "Search for crash info on both EntryPoint and DLL with same name (-enumScheme 2)",
            ModuleEnumerationScheme.All => "Search for crash info on all modules (-enumScheme 3)",
            _ => "Only read crashinfo from Exception if present (use -enumScheme 0)",
        }}");
    }
}
