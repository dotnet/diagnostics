// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using SOS.Hosting.DbgEng.Interop;
using SOS.Hosting.Interop;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "clrthreads", Help = "Lists the managed threads running.")]
    public sealed class ClrThreadsCommand(IServiceProvider services, RuntimeWrapper runtime, ITarget target, IMemoryService memory, IThreadService threads, IContextService context)
        : SosDacCommandBase(services, runtime)
    {
        private const uint SwitchedOutFiber = 0xbaadf00d;
        private const uint ThreadTypeSlot = 11; // TlsIdx_ThreadType in predeftlsslot.h
        private static readonly string[] s_hosting = ["Memory", "Task", "Sync", "Threadpool", "IOCompletion", "Assembly", "GC", "Security"];
        private static readonly (ulong Flag, string Name)[] s_specialThreadTypes =
        [
            (0x0001, "GC"), (0x0002, "Timer"), (0x0004, "Gate"), (0x0008, "DbgHelper"),
            (0x0010, "Shutdown"), (0x0020, "SuspendEE"), (0x0040, "Finalizer"),
            (0x0200, "ADUnloadHelper"), (0x0400, "ShutdownHelper"), (0x0800, "IOCompletion"),
            (0x1000, "ThreadpoolWorker"), (0x2000, "Wait"), (0x4000, "ProfilingAPIAttach"), (0x8000, "ProfilingAPIDetach"),
        ];

        [Option<bool>(Name = "-live", Help = "Only display threads known to the debugger.")]
        public bool Live { get; set; }

        [Option<bool>(Name = "-managedexception", Help = "Switch to the first thread with a managed exception.")]
        public bool ManagedException { get; set; }

        [Option<bool>(Name = "-special", Help = "Display special CLR threads.")]
        public bool Special { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Display debugger markup and links.")]
        public bool DmlEnabled { get; set; }

        public override void Invoke()
        {
            DacThreadStore store = new(Dac, memory, Console.CancellationToken);
            DacpThreadStoreData data = store.Read();
            Dictionary<uint, IThread> debuggerThreads = threads.EnumerateThreads().ToDictionary(thread => thread.ThreadId);
            if (ManagedException)
            {
                SwitchToExceptionThread(store, data.firstThread, debuggerThreads);
                return;
            }

            WriteLine($"{"ThreadCount:",-17} {data.threadCount}");
            WriteLine($"{"UnstartedThread:",-17} {data.unstartedThreadCount}");
            WriteLine($"{"BackgroundThread:",-17} {data.backgroundThreadCount}");
            WriteLine($"{"PendingThread:",-17} {data.pendingThreadCount}");
            WriteLine($"{"DeadThread:",-17} {data.deadThreadCount}");
            int hosting = data.fHostConfig & int.MaxValue;
            string capabilities = string.Join(", ", s_hosting.Where((_, index) => (hosting & (1 << index)) != 0));
            WriteLine($"{"Hosted Runtime:",-17} {(hosting == 0 ? "no" : $"yes ({capabilities})")}");
            bool hostedTask = (hosting & 2) != 0;
            bool dml = UseDml(target.Host.HostType, DmlEnabled);
            bool kernel = Services.GetService<INativeDebugControl2>() is INativeDebugControl2 control &&
                control.GetDebuggeeType(out DEBUG_CLASS kind, out _) == 0 && kind == DEBUG_CLASS.KERNEL;

            int width = memory.PointerSize * 2;
            string header = $"{"DBG",4} {"ID",4} {"OSID",8} {"ThreadOBJ".PadRight(Math.Max(9, width))} {"State",8} {"GC Mode",-11} " +
                $"{"GC Alloc Context".PadRight(1 + width * 2)} {"Domain".PadRight(width)} {"Count",-5} Apt ";
            WriteLine("Lock".PadLeft(header.IndexOf("Count", StringComparison.Ordinal) + 4));
            WriteLine(header + (hostedTask ? "Fiber".PadRight(memory.PointerSize * 2 + 1) : "") + "Exception");
            foreach ((ClrDataAddress address, DacpThreadData thread) in store.Enumerate(data.firstThread))
            {
                uint osId = unchecked((uint)thread.osThreadId);
                bool fiber = osId == SwitchedOutFiber;
                debuggerThreads.TryGetValue(osId, out IThread debuggerThread);
                if (!kernel && !fiber && Live && debuggerThread is null)
                {
                    continue;
                }

                string debuggerId = kernel ? "" : fiber ? "<<<<" : debuggerThread?.ThreadIndex.ToString() ?? "XXXX";
                string domain = GetDomain(thread);
                string osIdText = fiber ? "0" : $"{osId:x}";
                string mode = thread.preemptiveGCDisabled == 1 ? "Cooperative" : "Preemptive";
                string alloc = $"{Pointer(thread.allocContextPtr)}:{Pointer(thread.allocContextLimit)}";
                string lockCount = thread.lockCount < 0 ? thread.lockCount.ToString("D5") : thread.lockCount.ToString();
                Console.Write($"{debuggerId,4} {thread.corThreadId,4} {new string(' ', Math.Max(0, 8 - osIdText.Length))}");
                Console.WriteDmlExec(osIdText, dml && debuggerThread is not null ? $"~~[{osIdText}]s" : null, forceDml: dml);
                Console.Write($" {Pointer(address).PadRight(Math.Max(9, width))} {thread.state,8:x} {mode,-11} {alloc} ");
                Console.WriteDmlExec(domain, dml && domain != "<error>" ? $"!DumpDomain /d {domain}" : null, forceDml: dml);
                Console.Write($"{new string(' ', Math.Max(0, width - domain.Length))} {lockCount,-5} {GetApartment(debuggerThread),-3} ");
                if (hostedTask)
                {
                    Console.Write(Pointer(thread.fiberData) + " ");
                }
                if (address == data.finalizerThread)
                {
                    Console.Write("(Finalizer) ");
                }
                if (address == data.gcThread)
                {
                    Console.Write("(GC) ");
                }
                if ((thread.state & 0x01000000) != 0)
                {
                    Console.Write("(Threadpool Worker) ");
                }
                else if ((thread.state & 0x08000000) != 0)
                {
                    Console.Write("(Threadpool Completion Port) ");
                }
                WriteException(store.ReadLastException(thread), thread.firstNestedException != 0, dml);
                WriteLine();
            }
            if (Special)
            {
                WriteSpecialThreads(debuggerThreads.Values);
            }
        }

        private unsafe void WriteSpecialThreads(IEnumerable<IThread> debuggerThreads)
        {
            if (!OperatingSystem.IsWindows())
            {
                WriteLine();
                WriteLine("-special not supported.");
                return;
            }
            if (target.OperatingSystem != OSPlatform.Windows)
            {
                WriteLine("Special thread information is only supported on Windows targets.");
                return;
            }
            if (Services.GetService<INativeDebuggerDumpService>()?.IsMinidumpSafeModeEnabled() == 0 && IsMinidumpWithoutFullMemory())
            {
                WriteLine("Special thread information is not available in mini dumps.");
                return;
            }
            CheckDacLayoutVersion();

            WriteLine();
            uint tlsIndex;
            if (Dac.GetTLSIndex(&tlsIndex) < 0)
            {
                throw new DiagnosticsException("Failed to retrieve Tls Data index");
            }

            uint pointerSize = (uint)memory.PointerSize;
            uint tebTlsOffset = pointerSize == 8 ? 0x58u : 0x2cu;
            // GetTLSIndex packs the module slot in the low word and the offset within the module in bits 16-30.
            uint moduleSlotOffset = (tlsIndex & 0xFFFF) * pointerSize;
            uint eeTlsDataOffset = ((tlsIndex & 0x7FFF0000) >> 16) + 2 * pointerSize;
            WriteLine("          OSID Special thread type");
            foreach (IThread thread in debuggerThreads)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                ulong teb = thread.GetThreadTeb();
                if (teb == 0)
                {
                    WriteLine($"Failed to get Teb for Thread {thread.ThreadId:x}");
                    continue;
                }
                if (!memory.ReadPointer(teb + tebTlsOffset, out ulong tlsArray))
                {
                    WriteLine($"Failed to get Tls expansion slots for thread {thread.ThreadId:x}");
                    continue;
                }
                if (tlsArray == 0)
                {
                    continue;
                }
                if (!memory.ReadPointer(tlsArray + moduleSlotOffset, out ulong moduleTls))
                {
                    WriteLine($"Failed to get Tls expansion slots for thread {thread.ThreadId:x}");
                    continue;
                }
                if (moduleTls == 0)
                {
                    continue;
                }
                if (!memory.ReadPointer(moduleTls + eeTlsDataOffset, out ulong eeTlsData))
                {
                    WriteLine($"Failed to get CLR Tls data for thread {thread.ThreadId:x}");
                    continue;
                }
                if (eeTlsData == 0)
                {
                    continue;
                }
                if (!memory.ReadPointer(eeTlsData + ThreadTypeSlot * pointerSize, out ulong flags))
                {
                    WriteLine($"Failed to get thread type info not found for thread {thread.ThreadId:x}");
                    continue;
                }
                if (flags != 0)
                {
                    string roles = string.Concat(s_specialThreadTypes.Where(role => (flags & role.Flag) != 0).Select(role => role.Name + " "));
                    WriteLine($"     {thread.ThreadIndex,4} {thread.ThreadId,4:x} {roles,4}");
                }
            }
        }

        private void SwitchToExceptionThread(DacThreadStore store, ClrDataAddress firstThread, Dictionary<uint, IThread> debuggerThreads)
        {
            foreach ((_, DacpThreadData thread) in store.Enumerate(firstThread))
            {
                uint id = unchecked((uint)thread.osThreadId);
                if (debuggerThreads.ContainsKey(id) && store.ReadLastException(thread) != 0)
                {
                    context.SetCurrentThread(id);
                    if (context.GetCurrentThread()?.ThreadId == id)
                    {
                        WriteLine($"Found managed exception on thread {id:x}");
                        return;
                    }
                }
            }
        }

        private unsafe string GetDomain(DacpThreadData thread)
        {
            ClrDataAddress domain = thread.domain;
            return domain != 0 || Dac.GetDomainFromContext(thread.context, &domain) >= 0 ? Pointer(domain) : "<error>";
        }

        private string GetApartment(IThread thread)
        {
            if (thread is null || thread.ThreadIndex == 0 || target.OperatingSystem != OSPlatform.Windows || !OperatingSystem.IsWindows())
            {
                return "Ukn";
            }
            ulong teb = thread.GetThreadTeb();
            // TEB.ReservedForOle and SOleTlsData.dwFlags are laid out for the target pointer size.
            ulong oleOffset = memory.PointerSize == 8 ? 0x1758UL : 0xf80UL;
            if (teb == 0 || !memory.ReadPointer(teb + oleOffset, out ulong ole) || ole == 0 ||
                !memory.ReadDword(ole + (uint)(2 * memory.PointerSize + sizeof(uint)), out uint flags))
            {
                return "Ukn";
            }
            return (flags & 0x80) != 0 ? "STA" : (flags & 0x100) != 0 ? "MTA" : (flags & 0x800) != 0 ? "NTA" : "Ukn";
        }

        private void WriteException(ulong address, bool nested, bool dml)
        {
            if (address == 0 || !memory.ReadPointer(address, out ulong methodTable))
            {
                return;
            }
            string name = DacCommandHelpers.GetMethodTableName(Dac, AsDacAddress(methodTable));
            string pointer = Pointer(address);
            if (name is null)
            {
                Console.Write($"<Invalid Object> ({pointer})");
            }
            else
            {
                Console.Write(name + " ");
                Console.WriteDmlExec(pointer, dml ? $"!PrintException /d {pointer}" : null, forceDml: dml);
            }
            if (nested)
            {
                Console.Write(" (nested exceptions)");
            }
        }

        private string Pointer(ulong address) => DacCommandHelpers.FormatDacAddress(address, memory.PointerSize, target.OperatingSystem == OSPlatform.Windows);
    }
}
