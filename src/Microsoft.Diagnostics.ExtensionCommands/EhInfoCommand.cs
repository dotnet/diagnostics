// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static Microsoft.Diagnostics.DataContractReader.Legacy.DACEHInfo.EHClauseType;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "ehinfo", Help = "Displays the exception handling blocks in a JIT-ed method.")]
    public sealed class EhInfoCommand(IServiceProvider services, RuntimeWrapper runtime, IRuntime runtimeInfo, IMemoryService memory, ITarget target) : SosDacCommandBase(services, runtime)
    {
        private const int Abort = unchecked((int)0x80004004);

        [Argument<string>(Name = "address", Help = "MethodDesc or instruction pointer in hexadecimal or a debugger expression.")]
        public string Address { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (Address is null)
            {
                throw new DiagnosticsException("Specify a MethodDesc or instruction pointer.");
            }
            if (!TryParseAddressOrExpression(Address, out ulong address))
            {
                throw new DiagnosticsException($"Invalid parameter {Address}");
            }

            int pointerSize = memory.PointerSize;
            bool windows = target.OperatingSystem == OSPlatform.Windows;
            ClrDataAddress methodDesc = ToClrDataAddress(address, pointerSize);
            DacpMethodDescData method = default;
            DacpCodeHeaderData header = default;
            if (methodDesc == 0 || Dac.GetMethodDescData(methodDesc, 0, &method, 0, null, null) != 0)
            {
                methodDesc = Dac.GetCodeHeaderData(methodDesc, &header) == 0 ? header.MethodDescPtr : default;
                if (methodDesc == 0 || Dac.GetMethodDescData(methodDesc, 0, &method, 0, null, null) != 0)
                {
                    Console.WriteLine($"{DacCommandHelpers.FormatDacAddress(methodDesc, pointerSize, upperCase: windows)} is not a MethodDesc");
                    return;
                }
            }
            if (method.bHasNativeCode == 0)
            {
                Console.WriteLine("No EH info available");
                return;
            }
            if (Dac.GetCodeHeaderData(method.NativeCodeAddr, &header) != 0)
            {
                Console.WriteLine("Unable to get codeHeader information");
                return;
            }

            bool dml = UseDml(target.Host.HostType, DmlEnabled);
            Console.Write("MethodDesc:   ");
            DacCommandHelpers.WriteDacAddressLink(Console, method.MethodDescPtr, pointerSize, "DumpMD", dml, forceDml: dml);
            Console.WriteLine();
            DacMethodDescRenderer renderer = new(Dac, Console, pointerSize, windows, runtimeInfo.RuntimeVersion, dml);
            renderer.Write(method.MethodDescPtr);
            Console.WriteLine();

            ClauseList clauses = new(Console.CancellationToken);
            GCHandle handle = GCHandle.Alloc(clauses);
            int hr;
            try
            {
                // DUMPEHINFO is cdecl on x86; the projection only passes the callback pointer through.
                delegate* unmanaged[Cdecl]<uint, uint, DACEHInfo*, void*, int> callback = &CollectClause;
                hr = Dac.TraverseEHInfo(method.NativeCodeAddr, (delegate* unmanaged<uint, uint, DACEHInfo*, void*, int>)callback, (void*)GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
            if (clauses.Error != null)
            {
                ExceptionDispatchInfo.Throw(clauses.Error);
            }
            foreach ((uint index, DACEHInfo clause) in clauses.Entries)
            {
                WriteClause(index, clause, ToTargetAddress(method.NativeCodeAddr, pointerSize), windows && pointerSize == 8);
            }
            if (hr == Abort || clauses.Cancellation.IsCancellationRequested)
            {
                Console.WriteLine("<user aborted>");
            }
            else if (hr != 0)
            {
                throw new DiagnosticsException("Failed to perform EHInfo traverse");
            }
        }

        private void WriteClause(uint index, DACEHInfo clause, ulong methodStart, bool wide)
        {
            string kind = clause.clauseType switch
            {
                EHFault => "FAULT",
                EHFinally => "FINALLY",
                EHFilter => "FILTER",
                EHTyped => "TYPED",
                _ => "UNKNOWN",
            };
            Console.Write($"EHHandler {index}: {kind} ");
            if (clause.clauseType == EHTyped)
            {
                string catchType = clause.isCatchAllHandler != 0 ? "..."
                    : clause.moduleAddr == 0 ? DacCommandHelpers.GetMethodTableName(Dac, clause.mtCatch)
                    : SosMetadataTypeName.Read(Dac, memory, clause.moduleAddr, clause.tokCatch);
                Console.Write($"catch({catchType}) ");
            }
            if (clause.isDuplicateClause != 0)
            {
                bool cloned = clause.clauseType == EHFinally && target.Architecture is Architecture.X64 or Architecture.Arm64 &&
                    clause.tryStartOffset.Equals(clause.tryEndOffset) && clause.tryStartOffset.Equals(clause.handlerStartOffset);
                Console.Write(cloned ? "(cloned finally)" : "(duplicate)");
            }
            Console.WriteLine();
            WriteRange("Clause:  ", clause.tryStartOffset, clause.tryEndOffset);
            WriteRange("Handler: ", clause.handlerStartOffset, clause.handlerEndOffset);
            if (clause.clauseType == EHFilter)
            {
                Console.WriteLine($"Filter: [{Pointer(unchecked(methodStart + clause.filterOffset))}] [{unchecked((uint)(ulong)clause.filterOffset):x}]");
            }
            Console.WriteLine();

            string Pointer(ulong address) => wide ? $"{address >> 32:x8}`{unchecked((uint)address):x8}" : $"{unchecked((uint)address):x8}";
            void WriteRange(string label, ulong start, ulong end) =>
                Console.WriteLine($"{label}[{Pointer(unchecked(methodStart + start))}, {Pointer(unchecked(methodStart + end))}] [{unchecked((uint)start):x}, {unchecked((uint)end):x}]");
        }

        private sealed class ClauseList(CancellationToken cancellation)
        {
            public readonly CancellationToken Cancellation = cancellation;
            public readonly List<(uint Index, DACEHInfo Clause)> Entries = new();
            public Exception Error;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe int CollectClause(uint index, uint count, DACEHInfo* clause, void* context)
        {
            ClauseList list = (ClauseList)GCHandle.FromIntPtr((nint)context).Target;
            if (list.Cancellation.IsCancellationRequested)
            {
                return 0;
            }
            try
            {
                list.Entries.Add((index, *clause));
                return 1;
            }
            catch (Exception ex)
            {
                // A managed exception cannot escape the native traversal callback.
                list.Error = ex;
                return 0;
            }
        }
    }
}
