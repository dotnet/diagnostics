// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using Microsoft.Diagnostics.Clrma;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.ExtensionCommands;
using Microsoft.Diagnostics.Runtime.Utilities;
using SOS.Hosting;
using SOS.Hosting.DbgEng.Interop;

namespace SOS.Extensions
{
    /// <summary>
    /// Shared base class for debugger extension host services (<see cref="DbgEngHostServices"/> and <see cref="LldbHostServices"/>).
    /// </summary>
    public abstract class HostServices : Host, ISOSModule
    {
        internal IDebuggerServices DebuggerServices { get; set; }

        private readonly CommandService _commandService;
        private readonly SymbolService _symbolService;
        private readonly ImmutableArray<IDiagnosticsModule> _additionalModules;
        private ServiceContainer _serviceContainer;
        private TargetFromDebuggerServices _targetFromDebuggerServices;
        private ContextServiceFromDebuggerServices _contextServiceFromDebuggerServices;

        public string SOSPath { get; }

        public void FlushCheck() => DebuggerServices?.FlushCheck();

        static HostServices()
        {
#if NETFRAMEWORK
            AssemblyResolver.Enable();
#endif
            DiagnosticLoggingService.Initialize();
        }

        /// <summary>
        /// The host services instance. Only valid after Initialize is called.
        /// </summary>
        public static HostServices Instance { get; protected set; }

        /// <summary>
        /// The time out in minutes passed to the HTTP symbol store
        /// </summary>
        public static int DefaultTimeout { get; set; } = 4;

        /// <summary>
        /// The retry count passed to the HTTP symbol store
        /// </summary>
        public static int DefaultRetryCount { get; set; }

        /// <summary>
        /// Executes an SOS command (managed or native) and captures the output
        /// </summary>
        /// <param name="commandLine">command line to execute</param>
        /// <returns>list of output lines</returns>
        public IReadOnlyList<string> ExecuteCommand(string commandLine) => _commandService.ExecuteAndCapture(commandLine, _contextServiceFromDebuggerServices.Services);

        /// <summary>
        /// Executes a host debugger command and captures the output
        /// </summary>
        /// <param name="commandLine">command line to execute</param>
        /// <returns>list of output lines</returns>
        public IReadOnlyList<string> ExecuteHostCommand(string commandLine) => DebuggerServices.ExecuteHostCommand(commandLine, DEBUG_OUTPUT.NORMAL | DEBUG_OUTPUT.ERROR);

        protected HostServices(HostType hostType, string extensionPath, ImmutableArray<IDiagnosticsModule> additionalModules)
            : base(hostType)
        {
            SOSPath = extensionPath is not null ? Path.GetDirectoryName(extensionPath) : null;
            _additionalModules = additionalModules;

            _commandService = new CommandService(hostType == HostType.DbgEng ? ">!sos" : null);

            OnTargetCreate.Register((target) => {
                target.OnDestroyEvent.Register(() => {
                    if (_targetFromDebuggerServices == target)
                    {
                        _targetFromDebuggerServices = null;
                    }
                });

                // Warn if the dump was not collected by createdump (Linux/macOS only)
                IConsoleService console = Services.GetService<IConsoleService>();
                if (console != null)
                {
                    SpecialDiagInfo.WarnIfNotCreatedump(target, console);
                }
            });

            _symbolService = new SymbolService(this) {
                DefaultTimeout = DefaultTimeout,
                DefaultRetryCount = DefaultRetryCount
            };
        }

        public override bool DacSignatureVerificationEnabled
        {
            get
            {
                if (DebuggerServices is null)
                {
                    throw new InvalidOperationException("DacSignatureVerificationEnabled called too soon in initialization");
                }
                HResult hr = DebuggerServices.GetDacSignatureVerificationSettings(out bool value);
                if (hr.IsOK)
                {
                    return value;
                }
                // Return true (verify DAC signature) if any errors. Secure by default.
                return true;
            }
            set
            {
                throw new NotSupportedException("Changing the DacSignatureVerificationEnabled setting is not supported.");
            }
        }

        protected static ImmutableArray<IDiagnosticsModule> ValidateAdditionalModules(IEnumerable<IDiagnosticsModule> additionalModules)
        {
            if (additionalModules is null)
            {
                return ImmutableArray<IDiagnosticsModule>.Empty;
            }
            ImmutableArray<IDiagnosticsModule> modules = additionalModules.ToImmutableArray();
            foreach (IDiagnosticsModule module in modules)
            {
                if (module is null)
                {
                    throw new ArgumentException("Additional modules must not contain null.", nameof(additionalModules));
                }
            }
            return modules;
        }

        private protected int InitializeGlobalServices(IDebuggerServices debuggerServices, Action<ServiceContainer> registerHostSpecificServices)
        {
            try
            {
                ConsoleServiceFromDebuggerServices consoleService = new(debuggerServices);
                FileLoggingConsoleService fileLoggingConsoleService = new(consoleService);
                DiagnosticLoggingService.Instance.SetConsole(consoleService, fileLoggingConsoleService);

                // Register the default modules
                ServiceManager.RegisterModule(new SOSHostingModule());
                ServiceManager.RegisterModule(new AnalysisModule());
                ServiceManager.RegisterModule(new ClrmaModule());

                foreach (IDiagnosticsModule module in _additionalModules)
                {
                    ServiceManager.RegisterModule(module);
                }

                // Adding service factories is not allowed after this point.
                ServiceContainer serviceContainer = CreateServiceContainer();
                ServiceManager.RegisterCommands(_commandService);
                _serviceContainer = serviceContainer;

                // Add all the global services to the global service container
                serviceContainer.AddService<ISOSModule>(this);
                registerHostSpecificServices?.Invoke(serviceContainer);

                serviceContainer.AddService<ICommandService>(_commandService);
                serviceContainer.AddService<ISymbolService>(_symbolService);
                serviceContainer.AddService<IConsoleService>(fileLoggingConsoleService);
                serviceContainer.AddService<IConsoleFileLoggingService>(fileLoggingConsoleService);
                serviceContainer.AddService<IDiagnosticLoggingService>(DiagnosticLoggingService.Instance);

                _contextServiceFromDebuggerServices = new ContextServiceFromDebuggerServices(this, debuggerServices);
                serviceContainer.AddService<IContextService>(_contextServiceFromDebuggerServices);

                ThreadUnwindServiceFromDebuggerServices threadUnwindService = new(debuggerServices);
                serviceContainer.AddService<IThreadUnwindService>(threadUnwindService);

                // Add each extension command to the native debugger
                foreach ((string name, string help, IEnumerable<string> aliases) in _commandService.Commands)
                {
                    HResult hr = debuggerServices.AddCommand(name, help, aliases);
                    if (hr != HResult.S_OK)
                    {
                        Trace.TraceWarning($"Cannot add extension command {hr:X8} {name} - {help}");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        internal void RefreshSymbolPath()
        {
            if (DebuggerServices is null)
            {
                return;
            }
            HResult hr = DebuggerServices.GetSymbolPath(out string symbolPath);
            if (hr == HResult.S_OK)
            {
                if (!_symbolService.ParseSymbolPathFixDefault(symbolPath))
                {
                    Trace.TraceError("ParseSymbolPath FAILED: {0}", symbolPath);
                }
            }
            else
            {
                Trace.TraceError("DebuggerServices.GetSymbolPath FAILED: {0:X8}", hr);
            }
        }

        public int CreateTarget()
        {
            Trace.TraceInformation("HostServices.CreateTarget");
            if (_targetFromDebuggerServices != null || DebuggerServices == null)
            {
                return HResult.E_FAIL;
            }
            try
            {
                _targetFromDebuggerServices = new TargetFromDebuggerServices(DebuggerServices, this);
                _contextServiceFromDebuggerServices.SetCurrentTarget(_targetFromDebuggerServices);
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        public int UpdateTarget(uint processId)
        {
            Trace.TraceInformation("HostServices.UpdateTarget {0} #{1}", processId, _targetFromDebuggerServices != null ? _targetFromDebuggerServices.Id : "<none>");
            if (_targetFromDebuggerServices == null)
            {
                return CreateTarget();
            }
            else if (_targetFromDebuggerServices.ProcessId.GetValueOrDefault() != processId)
            {
                DestroyTarget();
                return CreateTarget();
            }
            return HResult.S_OK;
        }

        public void FlushTarget()
        {
            Trace.TraceInformation("HostServices.FlushTarget");
            _targetFromDebuggerServices?.Flush();
        }

        public void DestroyTarget()
        {
            Trace.TraceInformation("HostServices.DestroyTarget #{0}", _targetFromDebuggerServices != null ? _targetFromDebuggerServices.Id : "<none>");
            try
            {
                _targetFromDebuggerServices?.Destroy();
                _targetFromDebuggerServices = null;
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
            }
        }

        public virtual int DispatchCommand(string commandName, string commandArguments)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                return HResult.E_INVALIDARG;
            }
            if (_commandService is null)
            {
                return HResult.E_FAIL;
            }
            try
            {
                _commandService.Execute(commandName.ToLowerInvariant(), commandArguments, _contextServiceFromDebuggerServices.Services);
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                IConsoleService consoleService = Services.GetService<IConsoleService>();
                // TODO: when we can figure out how to deal with error messages in the scripts that are displayed on STDERROR under lldb
                //consoleService.WriteLineError(ex.Message);
                consoleService.WriteLine(ex.Message);
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        public void Uninitialize()
        {
            Trace.TraceInformation("HostServices.Uninitialize");
            try
            {
                DestoryTargets();
                _targetFromDebuggerServices = null;

                // Send shutdown event on exit
                OnShutdownEvent.Fire();

                // This turns off any logging to console now that debugger services will be released and the console service will no longer work.
                DiagnosticLoggingService.Instance.SetConsole(consoleService: null, fileLoggingService: null);

                // Dispose of the global services, including DebuggerServices and RemoteMemoryService, but not host services (this)
                _serviceContainer?.DisposeServices();
                DebuggerServices?.Dispose();
                DebuggerServices = null;

                OnUninitialize();

                // Clear HostService instance
                Instance = null;
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
            }
        }

        protected virtual void OnUninitialize()
        {
        }
    }
}
