// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Numerics;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class FindRootsState
{
    public int CondemnedGen { get; set; } = -1;
}

[Command(Name = "findroots", Aliases = ["FindRoots"], Help = "Finds and displays object roots across GC collections.")]
public sealed class FindRootsCommand(
    IServiceProvider services,
    ITarget? target = null,
    IClrNotificationService? notifications = null) : CommandBase(services)
{
    private const string HandlerName = "findroots";
    private const uint ClrNotificationException = 0xE0444143;

    [Option(Name = "-gen", Help = "Break at the end of the mark phase of the specified GC generation (0, 1, 2, or any).")]
    public string? Generation { get; set; }

    [Argument(Name = "object", Help = "The address of the object to find roots for.")]
    public string? ObjectAddress { get; set; }

    public override void Invoke()
    {
        string prefix = target?.Host.HostType == HostType.DbgEng ? "!" : string.Empty;
        if (target is null || target.IsDump)
        {
            WriteLine($"{prefix}findroots is not supported on a dump file.");
            return;
        }

        FindRootsState? state = Services.GetService<FindRootsState>();
        if (Generation is not null)
        {
            if (!TryParseGeneration(Generation, out ClrGcNotificationGeneration gcGenerations))
            {
                WriteUsage(prefix);
                return;
            }

            if (notifications is null)
            {
                throw new DiagnosticsException("findroots requires a live DbgEng or LLDB target.");
            }

            if (state is null)
            {
                throw new DiagnosticsException("FindRoots state service is unavailable.");
            }

            notifications.SetHandler(
                HandlerName,
                new FindRootsHandler(Console, notifications, state),
                gcGenerations: gcGenerations);
            return;
        }

        if (string.IsNullOrWhiteSpace(ObjectAddress) || !TryParseAddress(ObjectAddress, out ulong objAddr) || objAddr == 0)
        {
            WriteUsage(prefix);
            return;
        }

        if (state is null)
        {
            throw new DiagnosticsException("FindRoots state service is unavailable.");
        }

        if (!IsStoppedOnClrNotification(state))
        {
            WriteLine($"The command {prefix}findroots can only be used after the debugger stopped on a CLRN GC notification.");
            WriteLine($"At this time {prefix}gcroot should be used instead.");
            return;
        }

        IMemoryService memory = Services.GetService<IMemoryService>()
            ?? throw new DiagnosticsException("Memory service is unavailable.");
        RootCacheService rootCache = Services.GetService<RootCacheService>()
            ?? throw new DiagnosticsException("Root cache service is unavailable.");
        StaticVariableService staticVariables = Services.GetService<StaticVariableService>()
            ?? throw new DiagnosticsException("Static variable service is unavailable.");
        ManagedFileLineService fileLineService = Services.GetService<ManagedFileLineService>()
            ?? throw new DiagnosticsException("Managed file line service is unavailable.");

        GCRootCommand gcRoot = new(Services, memory, rootCache, staticVariables, fileLineService)
        {
            TargetAddress = objAddr.ToString("x"),
            AsGCGeneration = state.CondemnedGen,
        };
        gcRoot.Invoke();
    }

    private unsafe bool IsStoppedOnClrNotification(FindRootsState state)
    {
        if (state.CondemnedGen < 0)
        {
            return false;
        }

        IContextService? context = Services.GetService<IContextService>();
        RuntimeWrapper? wrapper = context?.GetCurrentRuntime()?.Services.GetService<RuntimeWrapper>();
        if (wrapper is not null &&
            wrapper.GetSosDac(out ISOSDacInterface sosDac) == 0 &&
            sosDac is ISOSDacInterface4 sosDac4)
        {
            ClrDataAddress[] arguments = new ClrDataAddress[3];
            int needed = 0;
            return sosDac4.GetClrNotification(arguments, arguments.Length, &needed) == 0;
        }

        // .NET Framework DAC lacks ISOSDacInterface4; fall back to DbgEng's last-event check.
        INativeDebugControl? control = Services.GetService<INativeDebugControl>();
        if (control is not null)
        {
            DEBUG_LAST_EVENT_INFO_EXCEPTION lastException = default;
            uint extraUsed = 0;
            if (control.GetLastEventInformation(
                    out DEBUG_EVENT type,
                    out _,
                    out _,
                    &lastException,
                    (uint)sizeof(DEBUG_LAST_EVENT_INFO_EXCEPTION),
                    &extraUsed,
                    null,
                    0,
                    null) == 0)
            {
                return type == DEBUG_EVENT.EXCEPTION
                    && extraUsed >= (uint)sizeof(DEBUG_LAST_EVENT_INFO_EXCEPTION)
                    && lastException.FirstChance != 0
                    && lastException.ExceptionRecord.ExceptionCode == ClrNotificationException;
            }
        }

        return false;
    }

    private static bool TryParseGeneration(string value, out ClrGcNotificationGeneration gcGenerations)
    {
        if (string.Equals(value, "any", StringComparison.OrdinalIgnoreCase))
        {
            gcGenerations = ClrGcNotificationGeneration.Any;
            return true;
        }

        if (int.TryParse(value, out int gen) && gen >= 0 && gen <= 2)
        {
            gcGenerations = (ClrGcNotificationGeneration)(1 << gen);
            return true;
        }

        gcGenerations = ClrGcNotificationGeneration.None;
        return false;
    }

    private void WriteUsage(string prefix)
    {
        WriteLine($"Incorrect options.  Usage:\n\t{prefix}findroots -gen <N>\n\t\twhere N is 0, 1, 2, or \"any\". OR\n\t{prefix}findroots <obj>");
    }

    private sealed class FindRootsHandler(
        IConsoleService console,
        IClrNotificationService notifications,
        FindRootsState state) : IClrNotificationHandler
    {
        public bool OnGcEvent(GcEvtArgs args)
        {
            if (args.type != GcEvtArgs.GcEvt_t.GC_MARK_END)
            {
                return false;
            }

            int condemnedGen = args.condemnedGeneration != 0
                ? BitOperations.TrailingZeroCount((uint)args.condemnedGeneration)
                : 0;
            state.CondemnedGen = condemnedGen;

            try
            {
                notifications.RemoveHandler(HandlerName);
            }
            catch (DiagnosticsException)
            {
                // Continue breaking even if clearing the notification fails.
            }

            console.WriteLine($"CLR notification: GC - Performing a gen {condemnedGen} collection. Determined surviving objects...");
            return true;
        }
    }
}
