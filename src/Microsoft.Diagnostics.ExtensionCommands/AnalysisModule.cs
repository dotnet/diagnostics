// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.FileFormats;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    /// <summary>
    /// Registers managed analysis services and commands.
    /// </summary>
    public sealed class AnalysisModule : IDiagnosticsModule
    {
        public void RegisterServices(IServiceRegistry registry)
        {
            if (registry is null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            registry.AddServiceFactory<ClrMDHelper>(ServiceScope.Runtime, ClrMDHelper.TryCreate);
            registry.AddProviderFactory<Action<LayoutManager>>(_ => RegisterLayouts);
            registry.AddService<DumpHeapService>(ServiceScope.Runtime);
            registry.AddService<GCHistory>(ServiceScope.Runtime);
            registry.AddService<ManagedFileLineService>(ServiceScope.Runtime);
            registry.AddService<LiveObjectService>(ServiceScope.Runtime);
            registry.AddServiceFactory<NativeAddressHelper>(ServiceScope.Target, NativeAddressHelper.TryCreate);
            registry.AddServiceFactory<BpmdService>(ServiceScope.Target, CreateBpmdService);
            registry.AddService<FindRootsState>(ServiceScope.Target);
            registry.AddService<StaticVariableService>(ServiceScope.Runtime);
            registry.AddService<RootCacheService>(ServiceScope.Runtime);
        }

        private static BpmdService CreateBpmdService(IServiceProvider services)
        {
            if (services.GetService<ITarget>() is not ITarget target ||
                target.IsDump ||
                services.GetService<IClrNotificationService>() is not IClrNotificationService notifications)
            {
                return null;
            }

            return new BpmdService(
                target,
                services.GetRequiredService<IMemoryService>(),
                services.GetRequiredService<IModuleService>(),
                services.GetRequiredService<IConsoleService>(),
                services.GetRequiredService<IContextService>(),
                notifications);
        }

        private static void RegisterLayouts(LayoutManager layoutManager) =>
            layoutManager
                .RegisterArray<byte>()
                .RegisterTStruct<SpecialDiagInfoHeader>()
                .RegisterTStruct<ClrEngineMetrics>();

        public void RegisterCommands(ICommandService commandService)
        {
            if (commandService is null)
            {
                throw new ArgumentNullException(nameof(commandService));
            }

            commandService.AddCommands<AnalyzeOOMCommand>();
            commandService.AddCommands<AssembliesCommand>();
            commandService.AddCommands<ClrThreadsCommand>();
            commandService.AddCommands<ComStateCommand>();
            commandService.AddCommands<CrashInfoCommand>();
            commandService.AddCommands<DumpAssemblyCommand>();
            commandService.AddCommands<DumpAsyncCommand>();
            commandService.AddCommands<DumpCcwCommand>();
            commandService.AddCommands<DumpConcurrentDictionaryCommand>();
            commandService.AddCommands<DumpConcurrentQueueCommand>();
            commandService.AddCommands<DumpDomainCommand>();
            commandService.AddCommands<DumpExceptionsCommand>();
            commandService.AddCommands<DumpGcDataCommand>();
            commandService.AddCommands<DumpModuleCommand>();
            commandService.AddCommands<DumpGenCommand>();
            commandService.AddCommands<DumpHeapCommand>();
            commandService.AddCommands<DumpHttpCommand>();
            commandService.AddCommands<DumpLogCommand>();
            commandService.AddCommands<DumpObjGCRefsCommand>();
            commandService.AddCommands<DumpObjCommand>();
            commandService.AddCommands<DumpAlcCommand>();
            commandService.AddCommands<DumpVcCommand>();
            commandService.AddCommands<DumpArrayCommand>();
            commandService.AddCommands<DumpClassCommand>();
            commandService.AddCommands<BpmdCommand>();
            commandService.AddCommands<DumpMdCommand>();
            commandService.AddCommands<Ip2mdCommand>();
            commandService.AddCommands<EhInfoCommand>();
            commandService.AddCommands<GcHandlesCommand>();
            commandService.AddCommands<FindAppDomainCommand>();
            commandService.AddCommands<EeVersionCommand>();
            commandService.AddCommands<DumpSigCommand>();
            commandService.AddCommands<DumpIlCommand>();
            commandService.AddCommands<DumpDelegateCommand>();
            commandService.AddCommands<DumpMtCommand>();
            commandService.AddCommands<DumpRequestsCommand>();
            commandService.AddCommands<DumpRcwCommand>();
            commandService.AddCommands<DumpRuntimeTypeCommand>();
            commandService.AddCommands<DumpStackCommand>();
            commandService.AddCommands<ClrStackCommand>();
            commandService.AddCommands<GCInfoCommand>();
            commandService.AddCommands<ClrUCommand>();
            commandService.AddCommands<WatsonBucketsCommand>();
            commandService.AddCommands<DumpStackObjectsCommand>();
            commandService.AddCommands<EEHeapCommand>();
            commandService.AddCommands<EnumMemCommand>();
            commandService.AddCommands<FinalizeQueueCommand>();
            commandService.AddCommands<FindEphemeralReferencesToLOHCommand>();
            commandService.AddCommands<FindPointersInCommand>();
            commandService.AddCommands<FindReferencesToEphemeralCommand>();
            commandService.AddCommands<GCHandleLeaksCommand>();
            commandService.AddCommands<GCHeapStatCommand>();
            commandService.AddCommands<FindRootsCommand>();
            commandService.AddCommands<GCRootCommand>();
            commandService.AddCommands<GCToNativeCommand>();
            commandService.AddCommands<GCWhereCommand>();
            commandService.AddCommands<HistClearCommand>();
            commandService.AddCommands<HistInitCommand>();
            commandService.AddCommands<HistObjCommand>();
            commandService.AddCommands<HistObjFindCommand>();
            commandService.AddCommands<HistRootCommand>();
            commandService.AddCommands<HistStatsCommand>();
            commandService.AddCommands<ConsoleLoggingCommand>();
            commandService.AddCommands<HelpCommand>();
            commandService.AddCommands<LoggingCommand>();
            commandService.AddCommands<SettingsCommand>();
            commandService.AddCommands<ModulesCommand>();
            commandService.AddCommands<Microsoft.Diagnostics.Tools.Dump.ReadMemoryCommand>();
            commandService.AddCommands<RegistersCommand>();
            commandService.AddCommands<RuntimesCommand>();
            commandService.AddCommands<SetClrPath>();
            commandService.AddCommands<SetSymbolServerCommand>();
            commandService.AddCommands<StatusCommand>();
            commandService.AddCommands<ThreadsCommand>();
            commandService.AddCommands<ListNearObjCommand>();
            commandService.AddCommands<MAddressCommand>();
            commandService.AddCommands<Name2EECommand>();
            commandService.AddCommands<NotReachableInRangeCommand>();
            commandService.AddCommands<ObjSizeCommand>();
            commandService.AddCommands<ParallelStacksCommand>();
            commandService.AddCommands<PathToCommand>();
            commandService.AddCommands<PrintExceptionCommand>();
            commandService.AddCommands<RcwCleanupListCommand>();
            commandService.AddCommands<SaveModuleCommand>();
#if DEBUG
            commandService.AddCommands<SimulateGCHeapCorruption>();
#endif
            commandService.AddCommands<SizeStatsCommand>();
            commandService.AddCommands<StopOnCatchCommand>();
            commandService.AddCommands<SyncBlkCommand>();
            commandService.AddCommands<TaskStateCommand>();
            commandService.AddCommands<ThreadPoolCommand>();
            commandService.AddCommands<ThreadPoolQueueCommand>();
            commandService.AddCommands<ThreadStateCommand>();
            commandService.AddCommands<TimersCommand>();
            commandService.AddCommands<Token2EECommand>();
            commandService.AddCommands<TraverseHeapCommand>();
            commandService.AddCommands<VerifyHeapCommand>();
            commandService.AddCommands<VerifyObjectCommand>();
        }
    }
}
