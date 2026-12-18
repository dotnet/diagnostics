// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "printexception", Aliases = new[] { "pe" }, Help = "Displays and formats fields of any object derived from the Exception class at the specified address.")]
    public sealed class PrintExceptionCommand(IServiceProvider services, RuntimeWrapper runtime, IRuntime runtimeInfo, ITarget target, IMemoryService memory,
        IContextService context, ManagedSourceLineService sourceLines) : SosDacCommandBase(services, runtime)
    {
        private const string NotAvailable = "<Not Available>";

        private DacpUsefulGlobalsData _globals;
        private bool _showLines;

        [Argument<string>(Name = "address", Help = "Exception object or COM callable wrapper address. Defaults to the current thread's last exception.")]
        public string? Address { get; set; }

        [Option<bool>(Name = "-nested", Help = "Display nested exceptions on the current thread.")]
        public bool Nested { get; set; }

        [Option<bool>(Name = "-lines", Aliases = new[] { "-l" }, Help = "Display source lines in the generated stack trace.")]
        public bool Lines { get; set; }

        [Option<bool>(Name = "-ccw", Help = "Treat the specified address as a COM callable wrapper.")]
        public bool Ccw { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Display debugger markup and links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            CheckDacLayoutVersion();
            DacpUsefulGlobalsData globals = default;
            if (Dac.GetUsefulGlobals(&globals) != 0 || globals.ExceptionMethodTable == 0)
            {
                throw new DiagnosticsException("Unable to read the DAC globals for System.Exception.");
            }
            _globals = globals;

            _showLines = Lines && sourceLines.SourceLinesEnabled;
            if (Lines && !_showLines)
            {
                WriteLine("In order for the option -lines to enable display of source information");
                WriteLine("the debugger must be configured to load the line number information from");
                WriteLine("the symbol files. Use the \".lines; .reload\" command to achieve this.");
            }

            DacThreadStore store = new(Dac, memory, Console.CancellationToken);
            uint? currentId = context.GetCurrentThread()?.ThreadId;
            (ClrDataAddress threadAddress, DacpThreadData thread) = currentId.HasValue
                ? store.Enumerate(store.Read().firstThread).FirstOrDefault(entry => unchecked((uint)entry.Thread.osThreadId) == currentId.Value)
                : default;
            ulong address;
            if (string.IsNullOrEmpty(Address))
            {
                if (Ccw)
                {
                    WriteLine("No CCW pointer specified");
                    return;
                }
                if (threadAddress == 0)
                {
                    WriteLine("The current thread is unmanaged");
                    return;
                }
                address = store.ReadLastException(thread);
                if (address == 0)
                {
                    WriteLine("There is no current managed exception on this thread");
                }
            }
            else
            {
                if (!TryParseAddressOrExpression(Address, out address) || address == 0)
                {
                    throw new DiagnosticsException($"Invalid {(Ccw ? "CCW pointer" : "exception object")} {Address}");
                }
                if (Ccw)
                {
                    DacpCCWData ccw = default;
                    if (Dac.GetCCWData(AsDacAddress(address), &ccw) == 0)
                    {
                        address = AsTargetAddress(ccw.managedObject);
                    }
                }
            }

            if (address != 0)
            {
                WriteExceptionAtAddress(address);
            }

            if (threadAddress == 0)
            {
                WriteLine("The current thread is unmanaged");
            }
            else if (thread.firstNestedException != 0 && !Nested)
            {
                WriteLine("There are nested exceptions on this thread. Run with -nested for details");
            }
            else if (Nested)
            {
                HashSet<ClrDataAddress> seen = new();
                for (ClrDataAddress current = thread.firstNestedException; current != 0;)
                {
                    Console.CancellationToken.ThrowIfCancellationRequested();
                    ClrDataAddress obj = 0;
                    ClrDataAddress next = 0;
                    if (!seen.Add(current) || Dac.GetNestedExceptionData(current, &obj, &next) != 0)
                    {
                        throw new DiagnosticsException($"Error retrieving nested exception info {Pointer(current)}");
                    }
                    WriteLine("\nNested exception -------------------------------------------------------------");
                    if (!WriteExceptionAtAddress(AsTargetAddress(obj)))
                    {
                        return;
                    }
                    current = next;
                }
            }
        }

        private unsafe bool WriteExceptionAtAddress(ulong address)
        {
            ClrDataAddress securityExceptionTable = 0;
            DacpObjectData obj = default;
            if (Dac.GetObjectData(AsDacAddress(address), &obj) != 0)
            {
                WriteLine($"Invalid exception object: {address:x16}");
                return false;
            }
            HashSet<ClrDataAddress> seen = new();
            for (ClrDataAddress table = obj.MethodTable; table != 0 && seen.Add(table);)
            {
                if (table == _globals.ExceptionMethodTable)
                {
                    DacpExceptionObjectData exception = default;
                    string type = Dac.GetMethodTableName(obj.MethodTable) ?? "<Unknown>";
                    ExceptionData data = Dac is ISOSDacInterface2 exceptionDac && exceptionDac.GetObjectExceptionData(AsDacAddress(address), &exception) >= 0
                        ? new ExceptionData(exception)
                        : LegacyExceptionDataReader.Read(Dac, memory, address, table);
                    WriteException(address, type, data, securityExceptionTable);
                    return true;
                }
                if (runtimeInfo.RuntimeType == RuntimeType.Desktop && securityExceptionTable == 0 &&
                    Dac.GetMethodTableName(table) == "System.Security.SecurityException")
                {
                    securityExceptionTable = table;
                }
                DacpMethodTableData mt = default;
                if (Dac.GetMethodTableData(table, &mt) != 0)
                {
                    break;
                }
                table = mt.parentMethodTable;
            }
            WriteLine("Not a valid exception object");
            return true;
        }

        private void WriteException(ulong address, string type, ExceptionData data, ClrDataAddress securityExceptionTable)
        {
            bool dml = UseDml(target.Host.HostType, DmlEnabled);
            Console.Write("Exception object: ");
            WriteDacAddressLink(Console, address, memory.PointerSize, "DumpObj", dml);
            WriteLine();
            WriteLine($"Exception type:   {type}");
            WriteLine($"Message:          {ReadString(data.Message)}");
            if (data.InnerException is not ClrDataAddress innerException)
            {
                WriteLine($"InnerException:   {NotAvailable}");
            }
            else if (innerException == 0)
            {
                WriteLine("InnerException:   <none>");
            }
            else if (memory.ReadPointer(AsTargetAddress(innerException), out ulong table))
            {
                string pointer = Pointer(innerException);
                string command = target.Host.HostType == HostType.DbgEng ? "!" : "";
                Console.Write($"InnerException:   {Dac.GetMethodTableName(AsDacAddress(table)) ?? "<Unknown>"}, Use ");
                Console.WriteDmlExec($"{command}printexception {pointer}", dml ? $"!PrintException /d {pointer}" : null, forceDml: dml);
                WriteLine(" to see more.");
            }
            else
            {
                WriteLine("InnerException:   <invalid MethodTable of inner exception>");
            }

            WriteLine("StackTrace (generated):");
            WriteStackTrace(data);
            WriteLine($"StackTraceString: {ReadString(data.StackTraceString)}");
            if (data.StackTraceString is ClrDataAddress stackTraceString && stackTraceString != 0)
            {
                WriteLine();
            }
            WriteLine($"HResult: {data.HResult?.ToString("x") ?? NotAvailable}");
            if (securityExceptionTable != 0 &&
                Dac.TryGetInstanceFieldAddress(memory, address, securityExceptionTable, "m_debugString", out ulong field, searchParents: false) &&
                memory.ReadPointer(field, out ulong debugString) && debugString != 0)
            {
                WriteLine($"SecurityException Message: {ReadString(AsDacAddress(debugString))}");
                WriteLine();
            }
        }

        private void WriteStackTrace(ExceptionData exception)
        {
            if (exception.StackTrace is not ClrDataAddress stackTrace)
            {
                WriteLine(NotAvailable);
                return;
            }
            switch (ExceptionStackTraceDecoder.Open(Dac, memory, runtimeInfo, stackTrace, _globals.ObjectMethodTable, out ExceptionStackTraceDecoder trace))
            {
                case ExceptionStackTraceDecoder.Status.Missing:
                    WriteLine("<none>");
                    return;
                case ExceptionStackTraceDecoder.Status.Unavailable:
                    WriteLine(NotAvailable);
                    return;
                case ExceptionStackTraceDecoder.Status.InvalidCount:
                    WriteLine("Unable to decipher generated stack trace");
                    return;
            }

            bool hardware = exception.XCode is int xcode &&
                (xcode != unchecked((int)0xe0434352) ||
                 unchecked((uint?)exception.HResult) is 0x80070216 or 0x80131516 or 0x80020012 or 0x80131537 or 0x80004003 or 0x80131541);
            int width = memory.PointerSize * 2;
            WriteLine($"    {"SP".PadRight(width)} {"IP".PadRight(width)} Function");
            for (ulong i = 0; i < trace.Count; i++)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                if (!trace.TryReadFrame(i, out ExceptionStackTraceDecoder.Frame frame))
                {
                    WriteLine(NotAvailable);
                    break;
                }
                ulong ip = frame.InstructionPointer;
                if ((target.Architecture == Architecture.X64 && hardware) || (target.Architecture == Architecture.X86 && (!hardware || i != 0)))
                {
                    ip++;
                }
                string? function = GetFunction(frame.MethodDesc, ip);
                if (function is null)
                {
                    continue;
                }
                string? file = null;
                int line = 0;
                bool hasSource = _showLines && ((!hardware || i != 0)
                    ? sourceLines.TryGetSourceLineForReturnAddress(ip, out file, out line)
                    : sourceLines.TryGetSourceLine(ip, out file, out line));
                string source = hasSource ? $" [{file} @ {line}]" : "";
                WriteLine($"    {Pointer(frame.StackPointer)} {Pointer(ip)} {function}{source}");
            }
            WriteLine();
        }

        private unsafe string? GetFunction(ClrDataAddress method, ulong ip)
        {
            DacpMethodDescData data = default;
            if (Dac.GetMethodDescData(method, 0, &data, 0, null, null) != 0)
            {
                return null;
            }
            Span<char> buffer = stackalloc char[1024];
            fixed (char* name = buffer)
            {
                string function = Dac.GetMethodDescName(method, (uint)buffer.Length, name, null) == 0 ? ReadNullTerminatedString(buffer) : "UNKNOWN";
                DacpModuleData module = default;
                string? moduleName = null;
                if (Dac.GetModuleData(data.ModulePtr, &module) == 0 && Dac.GetPEFileName(module.PEAssembly, (uint)buffer.Length, name, null) == 0)
                {
                    string path = ReadNullTerminatedString(buffer);
                    moduleName = path[(path.AsSpan().LastIndexOfAny('\\', '/') + 1)..];
                }
                int qualifier = function.IndexOf('!');
                if (string.IsNullOrEmpty(moduleName))
                {
                    moduleName = qualifier >= 0 ? function[..qualifier] : "UNKNOWN";
                }
                if (moduleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || moduleName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    moduleName = moduleName[..^4];
                }
                function = $"{moduleName}!{function[(qualifier + 1)..]}";
                uint displacement = unchecked((uint)(ip - AsTargetAddress(data.NativeCodeAddr)));
                return displacement != 0 ? $"{function}+0x{displacement:x}" : function;
            }
        }

        private unsafe string ReadString(ClrDataAddress? reference)
        {
            if (reference is not ClrDataAddress address)
            {
                return NotAvailable;
            }
            if (address == 0)
            {
                return "<none>";
            }
            // The desktop DAC requires a nonempty output buffer even when requesting the size.
            if (!memory.ReadDword(AsTargetAddress(address) + (uint)memory.PointerSize, out uint length) || length > 0x200000)
            {
                return "<Invalid Object>";
            }
            uint needed = length + 1;
            Span<char> text = needed <= 512 ? stackalloc char[(int)needed] : new char[needed];
            fixed (char* buffer = text)
            {
                return Dac.GetObjectStringData(address, (uint)text.Length, buffer, null) == 0 ? ReadNullTerminatedString(text) : "<Invalid Object>";
            }
        }

        private string Pointer(ulong address) => FormatDacAddress(address, memory.PointerSize, target.OperatingSystem == OSPlatform.Windows);
    }
}
