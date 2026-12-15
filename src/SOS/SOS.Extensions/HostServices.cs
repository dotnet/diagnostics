// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using Microsoft.Diagnostics.Clrma;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.ExtensionCommands;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;
using SOS.Hosting;
using SOS.Hosting.DbgEng.Interop;
using SOS.Hosting.Interop;

namespace SOS.Extensions
{
    /// <summary>
    /// The extension services Wrapper the native hosts are given
    /// </summary>
    public sealed class HostServices : COMCallableIUnknown, SOSLibrary.ISOSModule
    {
        private static readonly Guid IID_IHostServices = new("27B2CB8D-BDEE-4CBD-B6EF-75880D76D46F");

        /// <summary>
        /// This is the prototype of the native callback function.
        /// </summary>
        /// <param name="hostServices">The instance of the host services for the native code to use</param>
        /// <returns></returns>
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InitializeCallbackDelegate(
            IntPtr hostServices);

        internal IntPtr IHostServices { get; }

        internal DebuggerServices DebuggerServices { get; private set; }

        private readonly Host _host;
        private readonly CommandService _commandService;
        private readonly SymbolService _symbolService;
        private readonly HostWrapper _hostWrapper;
        private readonly ImmutableArray<IDiagnosticsModule> _additionalModules;
        private ServiceContainer _serviceContainer;
        private ServiceContainer _servicesWithManagedOnlyFilter;
        private TargetFromDebuggerServices _targetFromDebuggerServices;
        private ContextServiceFromDebuggerServices _contextServiceFromDebuggerServices;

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
        public static HostServices Instance { get; private set; }

        /// <summary>
        /// Returns the host interface instance
        /// </summary>
        public IHost Host => _host;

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

        /// <summary>
        /// Creates a new unmanaged <see cref="ICLRManagedAnalysis"/> COM instance bound to the active host.
        /// Invoked by the NativeAOT <c>CLRMACreateInstance</c> export.
        /// </summary>
        public static unsafe int CreateClrmaInstance(void** ppClrma)
        {
            if (ppClrma is null)
            {
                return HResult.E_INVALIDARG;
            }

            *ppClrma = null;
            try
            {
                HostServices instance = Instance;
                if (instance is null)
                {
                    return HResult.E_FAIL;
                }

                ClrmaManagedAnalysis analysis = new(instance._host);
                *ppClrma = ComInterfaceMarshaller<ICLRManagedAnalysis>.ConvertToUnmanaged(analysis);
                return *ppClrma is not null ? HResult.S_OK : HResult.E_FAIL;
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return Marshal.GetHRForException(ex);
            }
        }

        /// <summary>
        /// This is the main managed entry point that the native hosting code calls. It needs to be a single function
        /// and is restricted to just a string parameter because host APIs (i.e. desktop clr) have this narrow interface.
        /// </summary>
        /// <param name="extensionPath">Path and filename of native extensions to callback</param>
        /// <returns>hresult</returns>
        public static int Initialize(
            [MarshalAs(UnmanagedType.LPStr)] string extensionPath)
            => InitializeWithModules(extensionPath, Array.Empty<IDiagnosticsModule>());

        /// <summary>
        /// Initializes SOS with additional modules compiled into the host.
        /// </summary>
        /// <param name="extensionPath">Path and filename of native extensions to callback</param>
        /// <param name="additionalModules">Additional modules to register after the built-in modules</param>
        /// <returns>hresult</returns>
        public static int InitializeWithModules(
            [MarshalAs(UnmanagedType.LPStr)] string extensionPath,
            IEnumerable<IDiagnosticsModule> additionalModules)
        {
            if (additionalModules is null)
            {
                throw new ArgumentNullException(nameof(additionalModules));
            }
            ImmutableArray<IDiagnosticsModule> modules = additionalModules.ToImmutableArray();
            foreach (IDiagnosticsModule module in modules)
            {
                if (module is null)
                {
                    throw new ArgumentException("Additional modules must not contain null.", nameof(additionalModules));
                }
            }

            IntPtr extensionLibrary = default;
            try
            {
                extensionLibrary = DataTarget.PlatformFunctions.LoadLibrary(extensionPath);
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            {
                Trace.TraceError($"LoadLibrary({extensionPath}) FAILED {ex}");
            }
            if (extensionLibrary == default)
            {
                return HResult.E_FAIL;
            }
            InitializeCallbackDelegate initialializeCallback = SOSHost.GetDelegateFunction<InitializeCallbackDelegate>(extensionLibrary, "InitializeHostServices");
            if (initialializeCallback == null)
            {
                return HResult.E_FAIL;
            }
            Debug.Assert(Instance == null);
            Instance = new HostServices(extensionPath, extensionLibrary, modules);
            return initialializeCallback(Instance.IHostServices);
        }

        private HostServices(string extensionPath, IntPtr extensionsLibrary)
            : this(extensionPath, extensionsLibrary, ImmutableArray<IDiagnosticsModule>.Empty)
        {
        }

        private HostServices(string extensionPath, IntPtr extensionsLibrary, ImmutableArray<IDiagnosticsModule> additionalModules)
        {
            SOSPath = Path.GetDirectoryName(extensionPath);
            SOSHandle = extensionsLibrary;
            _additionalModules = additionalModules;

            _host = new HostForHostServices(this);
            _commandService = new CommandService(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ">!sos" : null);

            _host.OnTargetCreate.Register((target) => {
                target.OnDestroyEvent.Register(() => {
                    if (_targetFromDebuggerServices == target)
                    {
                        _targetFromDebuggerServices = null;
                    }
                });

                // Warn if the dump was not collected by createdump (Linux/macOS only)
                IConsoleService console = _host.Services.GetService<IConsoleService>();
                if (console != null)
                {
                    SpecialDiagInfo.WarnIfNotCreatedump(target, console);
                }
            });

            _symbolService = new SymbolService(_host) {
                DefaultTimeout = DefaultTimeout,
                DefaultRetryCount = DefaultRetryCount
            };

            _hostWrapper = new HostWrapper(_host);
            _hostWrapper.ServiceWrapper.AddServiceWrapper(IID_IHostServices, this);

            VTableBuilder builder = AddInterface(IID_IHostServices, validate: false);
            builder.AddMethod(new GetHostDelegate(GetHost));
            builder.AddMethod(new RegisterDebuggerServicesDelegate(RegisterDebuggerServices));
            builder.AddMethod(new CreateTargetDelegate(CreateTarget));
            builder.AddMethod(new UpdateTargetDelegate(UpdateTarget));
            builder.AddMethod(new FlushTargetDelegate(FlushTarget));
            builder.AddMethod(new DestroyTargetDelegate(DestroyTarget));
            builder.AddMethod(new DispatchCommandDelegate(DispatchCommand));
            builder.AddMethod(new UninitializeDelegate(Uninitialize));
            IHostServices = builder.Complete();

            AddRef();
        }

        protected override void Destroy()
        {
            Trace.TraceInformation("HostServices.Destroy");
            _hostWrapper.ServiceWrapper.RemoveServiceWrapper(IID_IHostServices);
            _hostWrapper.ReleaseWithCheck();
        }

        #region IHostServices

        private int GetHost(
            IntPtr self,
            out IntPtr host)
        {
            host = _hostWrapper.IHost;
            _hostWrapper.AddRef();
            return HResult.S_OK;
        }

        private int RegisterDebuggerServices(
            IntPtr self,
            IntPtr iunk)
        {
            Trace.TraceInformation("HostServices.RegisterDebuggerServices");
            if (iunk == IntPtr.Zero || DebuggerServices != null)
            {
                return HResult.E_FAIL;
            }
            // Create the wrapper for the host debugger services
            try
            {
                DebuggerServices = new DebuggerServices(iunk, _host.HostType);
            }
            catch (InvalidCastException ex)
            {
                Trace.TraceError(ex.Message);
                return HResult.E_NOINTERFACE;
            }
            HResult hr;
            try
            {
                ConsoleServiceFromDebuggerServices consoleService = new(DebuggerServices);
                FileLoggingConsoleService fileLoggingConsoleService = new(consoleService);
                DiagnosticLoggingService.Instance.SetConsole(consoleService, fileLoggingConsoleService);

                // Register the default modules
                _host.ServiceManager.RegisterModule(new SOSHostingModule());
                _host.ServiceManager.RegisterModule(new AnalysisModule());
                _host.ServiceManager.RegisterModule(new ClrmaModule());

                foreach (IDiagnosticsModule module in _additionalModules)
                {
                    _host.ServiceManager.RegisterModule(module);
                }

                // Adding service factories is not allowed after this point.
                ServiceContainer serviceContainer = _host.CreateServiceContainer();
                _host.ServiceManager.RegisterCommands(_commandService);
                _serviceContainer = serviceContainer;

                // Add all the global services to the global service container
                serviceContainer.AddService<SOSLibrary.ISOSModule>(this);
                serviceContainer.AddService<SOSHost.INativeDebugger>(DebuggerServices);

                // Optional SOS-defined interfaces implemented by the native debugger adapters.
                DebuggerComService<INativeDebuggerExpressionService>.Register(serviceContainer, iunk);
                DebuggerComService<INativeDebuggerDumpService>.Register(serviceContainer, iunk);
                // DbgEng interfaces forwarded by DbgEngServices to its IDebugClient.
                // The live event service borrows this client and owns the child client it creates.
                DebuggerComService<INativeDebugClient>.Register(serviceContainer, iunk);
                DebuggerComService<INativeDebugControl>.Register(serviceContainer, iunk);
                DebuggerComService<INativeDebugSymbols>.Register(serviceContainer, iunk);
                DebuggerComService<INativeDebugSymbols3>.Register(serviceContainer, iunk);
                DebuggerComService<INativeDebugSystemObjects>.Register(serviceContainer, iunk);

                // ILLDBServices is implemented by the LLDB plugin, not by DbgEng.
                DebuggerComService<INativeLldbServices>.Register(serviceContainer, iunk);
                DebuggerComService<INativeLldbServices2>.Register(serviceContainer, iunk);

                serviceContainer.AddService<ICommandService>(_commandService);
                serviceContainer.AddService<ISymbolService>(_symbolService);
                serviceContainer.AddService<IConsoleService>(fileLoggingConsoleService);
                serviceContainer.AddService<IConsoleFileLoggingService>(fileLoggingConsoleService);
                serviceContainer.AddService<IDiagnosticLoggingService>(DiagnosticLoggingService.Instance);

                _contextServiceFromDebuggerServices = new ContextServiceFromDebuggerServices(_host, DebuggerServices);
                serviceContainer.AddService<IContextService>(_contextServiceFromDebuggerServices);

                ThreadUnwindServiceFromDebuggerServices threadUnwindService = new(DebuggerServices);
                serviceContainer.AddService<IThreadUnwindService>(threadUnwindService);

                // Used to invoke only managed commands
                _servicesWithManagedOnlyFilter = new(_contextServiceFromDebuggerServices.Services);
                _servicesWithManagedOnlyFilter.AddService(new SOSCommandBase.ManagedOnlyCommandFilter());

                // Add each extension command to the native debugger
                foreach ((string name, string help, IEnumerable<string> aliases) in _commandService.Commands)
                {
                    hr = DebuggerServices.AddCommand(name, help, aliases);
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
            try
            {
                RemoteMemoryService remoteMemoryService = new(iunk);
                // This service needs another reference since it is implemented as part of IDebuggerServices and gets
                // disposed in Uninitialize() below by the DisposeServices call.
                remoteMemoryService.AddRef();
                _host.ServiceContainer.AddService<IRemoteMemoryService>(remoteMemoryService);
            }
            catch (InvalidCastException)
            {
            }
            try
            {
                ThreadStackTraceService threadStackTraceService = new(iunk);
                // This service needs another reference since it is implemented as part of IDebuggerServices and gets
                // disposed in Uninitialize() below by the DisposeServices call.
                threadStackTraceService.AddRef();
                _host.ServiceContainer.AddService<IThreadStackTraceService>(threadStackTraceService);
            }
            catch (InvalidCastException)
            {
                Trace.TraceInformation("Debugger stack trace service is not available.");
            }
            hr = DebuggerServices.GetSymbolPath(out string symbolPath);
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
            return HResult.S_OK;
        }

        private int CreateTarget(
            IntPtr self)
        {
            Trace.TraceInformation("HostServices.CreateTarget");
            if (_targetFromDebuggerServices != null || DebuggerServices == null)
            {
                return HResult.E_FAIL;
            }
            try
            {
                _targetFromDebuggerServices = new TargetFromDebuggerServices(DebuggerServices, _host);
                _contextServiceFromDebuggerServices.SetCurrentTarget(_targetFromDebuggerServices);
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        private int UpdateTarget(
            IntPtr self,
            uint processId)
        {
            Trace.TraceInformation("HostServices.UpdateTarget {0} #{1}", processId, _targetFromDebuggerServices != null ? _targetFromDebuggerServices.Id : "<none>");
            if (_targetFromDebuggerServices == null)
            {
                return CreateTarget(self);
            }
            else if (_targetFromDebuggerServices.ProcessId.GetValueOrDefault() != processId)
            {
                DestroyTarget(self);
                return CreateTarget(self);
            }
            return HResult.S_OK;
        }

        private void FlushTarget(
            IntPtr self)
        {
            Trace.TraceInformation("HostServices.FlushTarget");
            _targetFromDebuggerServices?.Flush();
        }

        private void DestroyTarget(
            IntPtr self)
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

        private int DispatchCommand(
            IntPtr self,
            string commandName,
            string commandArguments,
            bool displayCommandNotFound)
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
                _commandService.Execute(commandName.ToLowerInvariant(), commandArguments, string.Equals(commandName, "help", StringComparison.OrdinalIgnoreCase) ?  _contextServiceFromDebuggerServices.Services : _servicesWithManagedOnlyFilter);
            }
            catch (Exception ex)
            {
                if (!displayCommandNotFound && ex is CommandNotFoundException)
                {
                    // Returning E_NOTIMPL means no managed command or it filtered away so execute the C++ version if one
                    return HResult.E_NOTIMPL;
                }
                Trace.TraceError(ex.ToString());
                IConsoleService consoleService = _host.Services.GetService<IConsoleService>();
                // TODO: when we can figure out how to deal with error messages in the scripts that are displayed on STDERROR under lldb
                //consoleService.WriteLineError(ex.Message);
                consoleService.WriteLine(ex.Message);
                return HResult.E_FAIL;
            }
            return HResult.S_OK;
        }

        private void Uninitialize(
            IntPtr self)
        {
            Trace.TraceInformation("HostServices.Uninitialize");
            try
            {
                _host.DestoryTargets();
                _targetFromDebuggerServices = null;

                // Send shutdown event on exit
                _host.OnShutdownEvent.Fire();

                // This turns off any logging to console now that debugger services will be released and the console service will no longer work.
                DiagnosticLoggingService.Instance.SetConsole(consoleService: null, fileLoggingService: null);

                // Dispose of the global services, including DebuggerServices and RemoteMemoryService, but not host services (this)
                if (_serviceContainer != null)
                {
                    _serviceContainer.DisposeServices();
                }
                else
                {
                    // Registration can fail before the global container owns the debugger wrapper.
                    DebuggerServices?.Dispose();
                }

                DebuggerServices = null;

                // Clear HostService instance
                Instance = null;

                // Release the host services wrapper
                this.ReleaseWithCheck();
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
            }
        }

        #endregion

        #region HostForHostServices

        internal sealed class HostForHostServices : Host
        {
            private readonly HostServices _hostServices;

            public HostForHostServices(HostServices hostServices)
                : base(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? HostType.DbgEng : HostType.Lldb)
            {
                _hostServices = hostServices;
            }

            public override bool DacSignatureVerificationEnabled
            {
                get
                {
                    if (_hostServices.DebuggerServices is null)
                    {
                        throw new InvalidOperationException("DacSignatureVerificationEnabled called too soon in initialization");
                    }
                    HResult hr = _hostServices.DebuggerServices.GetDacSignatureVerificationSettings(out bool value);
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
        }

        #endregion

        #region SOSLibrary.ISOSModule

        public string SOSPath { get; }

        public IntPtr SOSHandle { get; }

        #endregion

        #region IHostServices delegates

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetHostDelegate(
            [In] IntPtr self,
            [Out] out IntPtr host);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int RegisterDebuggerServicesDelegate(
            [In] IntPtr self,
            [In] IntPtr iunk);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int CreateTargetDelegate(
            [In] IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int UpdateTargetDelegate(
            [In] IntPtr self,
            [In] uint processId);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void FlushTargetDelegate(
            [In] IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void DestroyTargetDelegate(
            [In] IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int DispatchCommandDelegate(
            [In] IntPtr self,
            [In, MarshalAs(UnmanagedType.LPStr)] string commandName,
            [In, MarshalAs(UnmanagedType.LPStr)] string commandArguments,
            bool displayCommandNotFound);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void UninitializeDelegate(
            [In] IntPtr self);

        #endregion
    }
}
