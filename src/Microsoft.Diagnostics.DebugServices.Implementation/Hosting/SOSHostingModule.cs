// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    /// <summary>
    /// Registers native SOS hosting services and commands.
    /// </summary>
    public sealed class SOSHostingModule : IDiagnosticsModule
    {
        public void RegisterServices(IServiceRegistry registry)
        {
            if (registry is null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            registry.AddService<IHostAssetResolver, HostAssetResolver>(ServiceScope.Global);
            registry.AddService<IClrDataProcessActivator, ClrDataProcessActivator>(ServiceScope.Global);
            registry.AddServiceFactory<IClrNotificationService>(ServiceScope.Target, CreateClrNotificationService);
            registry.AddService<RuntimeWrapper>(ServiceScope.Runtime);
            registry.AddService<ManagedSourceLineService>(ServiceScope.Runtime);
        }

        private static IClrNotificationService CreateClrNotificationService(IServiceProvider services)
        {
            if (services.GetService<ITarget>() is not ITarget target || target.IsDump)
            {
                return null;
            }

            IContextService context = services.GetRequiredService<IContextService>();
            if (target.Host.HostType == HostType.DbgEng)
            {
                return new DbgEngClrNotificationService(
                    services.GetRequiredService<INativeDebugClient>(),
                    services.GetRequiredService<INativeDebugControl>(),
                    context);
            }
            if (target.Host.HostType == HostType.Lldb)
            {
                return new LldbClrNotificationService(
                    services.GetRequiredService<INativeLldbServices>(),
                    context);
            }
            return null;
        }

        public void RegisterCommands(ICommandService commandService)
        {
            if (commandService is null)
            {
                throw new ArgumentNullException(nameof(commandService));
            }
        }
    }
}
