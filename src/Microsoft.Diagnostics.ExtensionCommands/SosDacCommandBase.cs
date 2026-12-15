// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.ExtensionCommands;

public abstract class SosDacCommandBase : CommandBase
{
    private const int SupportedDacLayoutVersion = 5; // SOS_BREAKING_CHANGE_VERSION in sospriv.h

    private readonly RuntimeWrapper _runtime;
    private ISOSDacInterface? _dac;
    private int? _pointerSize;

    private protected SosDacCommandBase(IServiceProvider services, RuntimeWrapper runtime)
        : base(services)
    {
        _runtime = runtime;
    }

    [FilterInvoke(Message = ClrRuntimeCommandBase.RuntimeNotFoundMessage)]
    public static bool FilterInvoke(IServiceProvider services) => services.GetService<RuntimeWrapper>() != null;

    private protected RuntimeWrapper Runtime => _runtime;

    private protected ISOSDacInterface Dac => _dac ??= GetDac();

    private int TargetPointerSize => _pointerSize ??= Services.GetRequiredService<IMemoryService>().PointerSize;

    private protected ulong AsDacAddress(ulong address) => ClrDataAddressHelpers.ToClrDataAddress(address, TargetPointerSize);

    private protected ulong AsTargetAddress(ulong address) => ClrDataAddressHelpers.ToTargetAddress(address, TargetPointerSize);

    private protected void CheckDacLayoutVersion()
    {
        if (Dac is ISOSDacInterface9 dac9 && dac9.GetBreakingChangeVersion() > SupportedDacLayoutVersion)
        {
            throw new DiagnosticsException("SOS needs to be upgraded for this version of the runtime. Some commands may not work correctly.");
        }
    }

    private protected bool WarnIfMinidumpSafeMode()
    {
        if (Services.GetService<INativeDebuggerDumpService>()?.IsMinidumpSafeModeEnabled() != 0)
        {
            return false;
        }

        Console.WriteLine("This command is not supported in a minidump without full memory");
        Console.WriteLine("To try the command anyway, run !MinidumpMode 0");
        return true;
    }

    private protected bool UseDml(HostType hostType, bool requested) => hostType == HostType.DbgEng && (requested || Console.SupportsDml);
    private protected bool TryParseAddressOrExpression(string? text, out ulong address)
    {
        return TryParseAddress(text, out address) ||
            (!string.IsNullOrWhiteSpace(text) && Services.GetService<INativeDebuggerExpressionService>()?.EvaluateExpression(text, out address) == 0);
    }

    private ISOSDacInterface GetDac()
    {
        int hr = _runtime.GetSosDac(out ISOSDacInterface dac);
        if (hr < 0)
        {
            throw new CommandNotFoundException(new[] { $"Unable to acquire ISOSDacInterface (0x{hr:X8})." });
        }
        return dac;
    }
}
