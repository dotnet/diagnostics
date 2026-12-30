// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Microsoft.Diagnostics.ExtensionCommands;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.TestHelpers;

namespace Microsoft.Diagnostics.DebugServices.UnitTests
{
    public partial class TestDbgEng : TestHost
    {
        private static DbgEngController _controller;

        public TestDbgEng(TestConfiguration config)
            : base(config)
        {
        }

        public override IReadOnlyList<string> ExecuteHostCommand(string commandLine) => HostServices.Instance.ExecuteHostCommand(commandLine);

        protected override ITarget GetTarget()
        {
            // Create/initialize dbgeng controller
            _controller ??= new DbgEngController(DbgEngPath, DumpFile, SOSPath);

            // The target is created on first use, like an SOS command would
            HostServices.Instance.FlushCheck();

            IContextService contextService = Host.Services.GetService<IContextService>();
            return contextService.GetCurrentTarget();
        }

        private static IHost Host => HostServices.Instance;

        private string DbgEngPath => TestConfiguration.MakeCanonicalPath(Config.AllSettings["DbgEngPath"]);

        private string SOSPath => TestConfiguration.MakeCanonicalPath(Config.AllSettings["SOSPath"]);

        public override string ToString() => "DbgEng: " + DumpFile;

        [GeneratedComClass]
        private sealed unsafe partial class DbgEngController : INativeDebugOutputCallbacks
        {
            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate int DebugCreateDelegate(
                ref Guid interfaceId,
                out IntPtr iinterface);

            private readonly CharToLineConverter _converter;

            internal readonly INativeDebugClient Client;
            internal readonly INativeDebugControl Control;
            internal readonly INativeDebugSymbols Symbols;

            internal DbgEngController(string dbgengPath, string dumpPath, string sosPath)
            {
                Trace.TraceInformation($"DbgEngController: {dbgengPath} {dumpPath} {sosPath}");
                _converter = new CharToLineConverter((text) => {
                    Trace.TraceInformation(text);
                });
                IntPtr dbgengLibrary = DataTarget.PlatformFunctions.LoadLibrary(dbgengPath);
                DebugCreateDelegate debugCreate = NativeInteropHelpers.GetDelegateFunction<DebugCreateDelegate>(dbgengLibrary, "DebugCreate");
                if (debugCreate == null)
                {
                    throw new DiagnosticsException($"DebugCreate export not found");
                }
                Guid iid = typeof(INativeDebugClient).GUID;
                HResult hr = debugCreate(ref iid, out IntPtr clientPtr);
                if (hr != HResult.S_OK || clientPtr == IntPtr.Zero)
                {
                    throw new DiagnosticsException($"DebugCreate FAILED {hr:X8}");
                }
                try
                {
                    Client = ComInterfaceMarshaller<INativeDebugClient>.ConvertToManaged((void*)clientPtr);
                    Control = (INativeDebugControl)Client;
                    Symbols = (INativeDebugSymbols)Client;
                }
                finally
                {
                    Marshal.Release(clientPtr);
                }

                IntPtr callbacksPtr = (IntPtr)ComInterfaceMarshaller<INativeDebugOutputCallbacks>.ConvertToUnmanaged(this);
                try
                {
                    hr = Client.SetOutputCallbacks(callbacksPtr);
                }
                finally
                {
                    Marshal.Release(callbacksPtr);
                }
                if (hr != HResult.S_OK)
                {
                    throw new DiagnosticsException($"SetOutputCallbacks FAILED {hr:X8}");
                }

                // Automatically enable/adjust symbol server support. Override the default cache path so
                // the cache isn't created in the debugger binaries .nuget package cache directory.
                string cachePath = Path.Combine(Environment.GetEnvironmentVariable("PROGRAMDATA"), "dbg", "sym");
                string sympath = $"{Path.GetDirectoryName(dumpPath)};cache*{cachePath};SRV*https://msdl.microsoft.com/download/symbols";
                byte[] sympathBytes = System.Text.Encoding.ASCII.GetBytes(sympath + "\0");
                fixed (byte* sympathPtr = sympathBytes)
                {
                    hr = Symbols.SetSymbolPath(sympathPtr);
                }
                if (hr != HResult.S_OK)
                {
                    Trace.TraceError($"SetSymbolPath({sympath}) FAILED {hr:X8}");
                }

                // Load dump file
                byte[] dumpPathBytes = System.Text.Encoding.ASCII.GetBytes(dumpPath + "\0");
                fixed (byte* dumpPathPtr = dumpPathBytes)
                {
                    hr = Client.OpenDumpFile(dumpPathPtr);
                }
                if (hr != HResult.S_OK)
                {
                    throw new DiagnosticsException($"OpenDumpFile({dumpPath} FAILED {hr:X8}");
                }
                ProcessEvents();

                // Load the sos extensions
                byte[] loadCmdBytes = System.Text.Encoding.ASCII.GetBytes($".load {sosPath}\0");
                fixed (byte* loadCmdPtr = loadCmdBytes)
                {
                    hr = Control.Execute(DEBUG_OUTCTL.ALL_CLIENTS, loadCmdPtr, DEBUG_EXECUTE.DEFAULT);
                }
                if (hr != HResult.S_OK)
                {
                    throw new DiagnosticsException($"Loading {sosPath} FAILED {hr:X8}");
                }

                // Set the HTTP symbol store timeout and retry count before the symbol path is added to the symbol service
                HostServices.DefaultTimeout = 6;
                HostServices.DefaultRetryCount = 5;

                // Initialize the extension host
                hr = DbgEngHostServices.Initialize(Client, sosPath, new IDiagnosticsModule[] { new AnalysisModule(), new ClrmaModule() });
                if (hr != HResult.S_OK)
                {
                    throw new DiagnosticsException($"DbgEngHostServices.Initialize({sosPath}) FAILED {hr:X8}");
                }

                ISymbolService symbolService = Host.Services.GetService<ISymbolService>();
                Trace.TraceInformation($"SymbolService: {symbolService}");
            }

            /// <summary>
            /// Wait for dbgeng events
            /// </summary>
            internal void ProcessEvents()
            {
                while (true)
                {
                    // Wait until the target stops
                    HResult hr = Control.WaitForEvent(DEBUG_WAIT.DEFAULT, uint.MaxValue);
                    if (hr == HResult.S_OK)
                    {
                        Trace.TraceInformation("ProcessEvents.WaitForEvent returned status {0}", ExecutionStatus);
                        if (!IsTargetRunning())
                        {
                            Trace.TraceInformation("ProcessEvents target stopped");
                            break;
                        }
                    }
                    else
                    {
                        Trace.TraceError("ProcessEvents.WaitForEvent FAILED {0:X8}", hr);
                        break;
                    }
                }
            }

            /// <summary>
            /// Returns true if the target is running code
            /// </summary>
            private bool IsTargetRunning()
            {
                switch (ExecutionStatus)
                {
                    case DEBUG_STATUS.GO:
                    case DEBUG_STATUS.GO_HANDLED:
                    case DEBUG_STATUS.GO_NOT_HANDLED:
                    case DEBUG_STATUS.STEP_OVER:
                    case DEBUG_STATUS.STEP_INTO:
                    case DEBUG_STATUS.STEP_BRANCH:
                        return true;
                }
                return false;
            }

            private DEBUG_STATUS ExecutionStatus
            {
                get
                {
                    HResult hr = Control.GetExecutionStatus(out DEBUG_STATUS status);
                    if (hr != HResult.S_OK)
                    {
                        throw new DiagnosticsException($"GetExecutionStatus FAILED {hr:X8}");
                    }
                    return status;
                }
                set
                {
                    HResult hr = Control.SetExecutionStatus(value);
                    if (hr != HResult.S_OK)
                    {
                        throw new DiagnosticsException($"SetExecutionStatus FAILED {hr:X8}");
                    }
                }
            }

            #region INativeDebugOutputCallbacks

            int INativeDebugOutputCallbacks.Output(DEBUG_OUTPUT mask, byte* text)
            {
                try
                {
                    if (text != null)
                    {
                        _converter.Input(Marshal.PtrToStringAnsi((IntPtr)text));
                    }
                }
                catch (Exception)
                {
                }
                return 0;
            }

            #endregion
        }
    }
}
