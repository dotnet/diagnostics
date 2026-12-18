// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "settings", Help = "Displays or modifies SOS settings.")]
[Command(Name = "dbgout", DefaultOptions = "--dbgout", Help = "Enables/disables (-off) internal SOS logging.")]
[Command(Name = "minidumpmode", Aliases = ["MinidumpMode", "Minidumpmode"], DefaultOptions = "--minidumpmode", Help = "Enables or disables protection against running unsafe commands on minidumps.")]
public sealed class SettingsCommand(
    IServiceProvider services,
    ISettingsService settingsService,
    IDiagnosticLoggingService? diagnosticLoggingService = null) : CommandBase(services)
{
    [Argument(Help = "Optional value for alias commands (for example, 0 or 1 for minidumpmode).")]
    public string? Value { get; set; }

    [Option(Name = "--usecdac", Help = "Controls cDAC usage: true (required), false (disabled), prefer (allow DAC fallback).")]
    public string? UseCDac { get; set; }

    [Option(Name = "--DacSignatureVerification", Aliases = ["-v"], Help = "Enforce the proper DAC certificate signing when loaded (true/false).")]
    public bool? DacSignatureVerification { get; set; }

    [Option(Name = "--minidump-safe-mode", Help = "Enable or disable protection against running unsafe commands on minidumps (true/false).")]
    public bool? MinidumpSafeMode { get; set; }

    [Option(Name = "--dbgout", Help = "Enables/disables (-off) internal SOS logging.")]
    public bool DbgOut { get; set; }

    [Option(Name = "-off", Help = "Disable internal SOS logging when used with --dbgout.")]
    public bool Off { get; set; }

    [Option(Name = "--minidumpmode", Help = "Queries or sets minidump safe mode (0 or 1).")]
    public bool MinidumpMode { get; set; }

    public override void Invoke()
    {
        if (DbgOut)
        {
            if (diagnosticLoggingService is null)
            {
                throw new DiagnosticsException("Diagnostic logging is not supported");
            }

            if (Off)
            {
                diagnosticLoggingService.Disable();
            }
            else
            {
                diagnosticLoggingService.Enable(filePath: null);
            }

            WriteLine($"Debug output logging {(diagnosticLoggingService.IsEnabled ? "enabled" : "disabled")}");
            return;
        }

        if (MinidumpMode)
        {
            InvokeMinidumpMode();
            return;
        }

        bool flush = false;
        if (UseCDac is not null)
        {
            settingsService.CDacLoadPolicy = UseCDac.ToLowerInvariant() switch
            {
                "true" => CDacLoadPolicy.OnlyUseCDac,
                "false" => CDacLoadPolicy.UseLegacyDac,
                "prefer" => CDacLoadPolicy.PreferCDac,
                _ => throw new DiagnosticsException($"Invalid --usecdac value '{UseCDac}'. Expected true, false, or prefer."),
            };
            flush = true;
        }

        if (DacSignatureVerification.HasValue)
        {
            settingsService.DacSignatureVerificationEnabled = DacSignatureVerification.Value;
            flush = true;
        }

        if (MinidumpSafeMode.HasValue)
        {
            settingsService.MinidumpSafeModeEnabled = MinidumpSafeMode.Value;
        }

        if (flush)
        {
            Services.GetService<ITarget>()?.Flush();
        }

        this.DisplaySettingService();
    }

    private void InvokeMinidumpMode()
    {
        if (Services.GetService<INativeDebuggerDumpService>() is null)
        {
            WriteLine("This command is only supported for Windows DbgEng targets");
            return;
        }

        ITarget? target = Services.GetService<ITarget>();
        if (target is not null && target.OperatingSystem != OSPlatform.Windows)
        {
            WriteLine("This command is only supported for Windows targets");
            return;
        }

        if (string.IsNullOrWhiteSpace(Value))
        {
            bool enabled = settingsService.MinidumpSafeModeEnabled;
            WriteLine($"Current mode: {(enabled ? "1" : "0")} - unsafe minidump commands are {(enabled ? "disabled" : "enabled")}.");
            return;
        }

        string trimmed = Value.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed.Substring(2);
        }

        if (!ulong.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong mode))
        {
            throw new DiagnosticsException($"Invalid argument '{Value}'.");
        }

        if (mode != 0 && mode != 1)
        {
            WriteLine("Mode must be 0 or 1");
            return;
        }

        settingsService.MinidumpSafeModeEnabled = mode == 1;
        WriteLine($"Unsafe minidump commands are {(settingsService.MinidumpSafeModeEnabled ? "disabled" : "enabled")}.");
    }
}
