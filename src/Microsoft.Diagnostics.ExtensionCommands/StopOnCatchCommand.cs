// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "stoponcatch", Aliases = ["StopOnCatch"], Help = "Breaks the next time a managed exception is caught during execution.")]
public sealed class StopOnCatchCommand(IServiceProvider services) : CommandBase(services)
{
    private const string HandlerName = "stoponcatch";

    public override void Invoke()
    {
        ITarget? target = Services.GetService<ITarget>();
        if (target is null || target.IsDump)
        {
            throw new DiagnosticsException("Live debugging session required.");
        }

        IClrNotificationService notifications = Services.GetService<IClrNotificationService>()
            ?? throw new DiagnosticsException("StopOnCatch requires a live DbgEng or LLDB target.");

        notifications.SetHandler(
            HandlerName,
            new StopOnCatchHandler(target, notifications),
            CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER);
        WriteLine("Debuggee will break the next time a managed exception is caught during execution");
    }

    private sealed class StopOnCatchHandler(
        ITarget target,
        IClrNotificationService notifications) : IClrNotificationHandler
    {
        public unsafe bool ExceptionCatcherEnter(IXCLRDataMethodInstance? method, uint offset)
        {
            try
            {
                if (method is not null)
                {
                    ClrDataAddress startAddr;
                    if (method.GetRepresentativeEntryAddress(&startAddr) >= 0)
                    {
                        target.SetOneShotBreakpoint((ulong)startAddr + offset);
                    }
                }
            }
            finally
            {
                notifications.RemoveHandler(HandlerName);
            }

            return false;
        }
    }
}
