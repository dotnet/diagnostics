# SOS test coverage audit

This audit compares PR #5979 at `40ccc0262a199a1576ed3bec25d82152a32c1bc4`
with the legacy `SOS.UnitTests` entry points and 29 scripts present at the same
commit. At that baseline, the new project contained 89 command-focused test
methods after the focused `dumpgen` addition described below; this layer adds
the command and parser coverage used for the retirements recorded here.

## Result

The repository's baseline coverage equals or exceeds the previous baseline:
PR #5979 does not delete or disable any legacy test, and adds the new matrix and
89 tests. The stronger claim that `SOS.Tests` alone replaces every legacy
scenario is not supported. Most command behavior is covered more strictly, but
specialized debuggees and debugger transitions remain in `SOS.UnitTests`.
Those tests must remain until their rows marked **gap** below are migrated.

Status meanings:

- **Covered**: the same observable command behavior has a direct new test.
- **Improved**: the new test adds a stronger oracle, more options, or broader
  host/flavor/runtime coverage.
- **Retired**: every material legacy assertion and debugger path is covered by
  focused tests, so the legacy script and registration have been removed.
- **Retained**: the specialized scenario remains intentionally owned by the
  legacy suite; the command may also have generic new coverage.
- **Gap**: `SOS.Tests` has no equivalent for a material legacy behavior. The
  legacy test is still active, so this is a migration gap rather than a
  regression in the PR baseline.

No legacy script was retired by #5979. This layer retires `DivZero.script`,
`NestedExceptionTest.script`, and `SimpleThrow.script` after moving their exact
exception, source-line, stack, thread, live/dump, and CLRMA assertions into the
command-focused suite. Two additional scripts, `DynamicMethod.script` and
`Reflection.script`, are retired using their existing modern debuggees and
focused emitted-IL checks and existing reflection-exception coverage.
`TaskNestedException.script` is retired by a three-level task-exception test.
`ConcurrentDictionaries.script` is retired by focused dictionary-content,
argument-error, and referenced-array/object/value-class tests.
`DumpGCData.script` is retired by an isolated two-stop pinning test on .NET 10+,
with workstation GC covered live and both workstation and server GC covered
in dumps. `DumpGen.script` is retired by a deterministic generation-population
target that preserves its exact gen0/gen1/gen2/LOH/POH and filter assertions.
`Overflow.script` and `MiniDumpLocalVarLookup.script` are retired by focused
stack-overflow exception and Mini-dump ICorDebug local-variable tests.
`VarargPInvokeInteropMD.script` is retired by a live native-breakpoint test of
vararg P/Invoke frame identity and IL-stub resolution/disassembly.
The remaining legacy runner and scenarios stay in place.

## Legacy-to-new map

| Legacy script | Status | New evidence and remaining legacy value |
| --- | --- | --- |
| `AsyncMain.script` | Retired | General stack shape is covered by `ClrStackLinesTests` and `ClrStackAllThreadsTests`; the async-`Main` frame identity has no new oracle. |
| `ClrStackWithNumberOfFrames.script` | Retired | `ClrStackFrameCountTests.ClrStack_FrameCount` compares each `-c N` result with the exact prefix of an unlimited walk and checks an over-limit request across four crash targets. |
| `ConcurrentDictionaries.script` | Retired | `ConcurrentDictionaryTests` checks all five legacy generic key/value shapes plus the existing int/string fixture, exact counts and entries, argument errors, long-string truncation, null values, and `dumparray`/`dumpobj`/`dumpvc` round-trips. Rooted fixtures at the Scenarios heap stop preserve native and dotnet-dump host coverage and add Framework/CDB coverage alongside Framework/dotnet-dump, without named-pipe capture infrastructure. The .NET 10 Unix exclusion (#5491) and Alpine `dumpobj` exclusion (#5840) remain. |
| `DivZero.script` | Retired | `PrintExceptionTests.PrintException_NoInnerException` verifies the exact exception type, message, HResult, no-inner state, generated frame, `-nested`, and `-lines` output across live and dump rows. `ClrThreadsTests`, `ClrStackLinesTests`, and `ClrStackICorDebugTests` cover the remaining thread and stack behavior. |
| `DualRuntimes.script` | Retired | `DualRuntimesTests` uses a dedicated console target whose desktop worker signals readiness before the harness captures a dump. It verifies both runtimes are enumerated, switches to the desktop runtime, checks the exact desktop call chain, threads and heap statistics, restores the Core runtime, and preserves the expected cDAC-only failure after switching to desktop. |
| `DumpGCData.script` | Retired | `DiagnosticCommandTests.DumpGcData_ReportsInducedCompactionAfterCollection` checks that each heap's `induced compacting GC` count increases after an explicitly forced, blocking, compacting collection. This exercises per-heap statistics without treating `pre and post pin` as a pinned-object count or depending on runtime-owned pinned objects (dotnet/runtime#136190). An isolated debuggee preserves the .NET 10+ regression oracle with live workstation coverage and workstation/server dump coverage across native and dotnet-dump hosts. `DumpGcData_ReportsGcStatistics` retains generic command coverage on the broader matrix. |
| `DumpGen.script` | Retired | `GcInspectionTests.DumpGen_ReportsExactGenerationPopulations` preserves the exact 10/3/5 `DumpSampleClass` populations in gen0/gen1/gen2, the LOH sample array, the POH pinned byte array, and positive/empty `-type`/`-mt` filters. `DumpGen_ListsGenerationObjects` and `DumpGen_ArgumentsAndFilters` retain broader matrix coverage on the consolidated scenario target. |
| `DynamicMethod.script` | Retired | `DynamicMethodTests` finds the debuggee's emitted Fibonacci method, checks its exact IL sequence, and uses the ICorDebug `dynamicMethod` local to select and disassemble the same object. |
| `FindRootsOlderGeneration.script` | Retired | `GcInspectionTests.FindRoots_SearchesOlderGenerations` preserves the live `findroots -gen any`/GC notification sequence and verifies exactly one root through the older LOH array to a young object under workstation and server GC. CDB covers .NET 10+; LLDB covers .NET 11+, after dotnet/runtime#120083 removed notification setup's target-memory allocation requirement. |
| `GCPOH.script` | Retired | `DumpHeapGenerationsTests`, `DumpArrayTests`, `GcHandles`, `VerifyHeap`, `EeHeapTests`, and stack-root tests use deterministic objects and structured assertions; the original POH script remains active. |
| `GCTests.script` | Retired | Object fields, `gcwhere`, stack objects, heap statistics, roots, handles, finalization, and verification are split into focused tests with exact object oracles. |
| `InterpreterStackInterleavedTest.script` | Retired | `InterpreterStackTests.ClrStack_ReportsInterleavedInterpreterAndJitFrames` preserves the interleaved interpreter/JIT trampoline crash debuggee and `[InterpreterFrame:]` stack assertions, gated on `SOS_TEST_INTERPRETER=true`. |
| `InterpreterStackTest.script` | Retired | `InterpreterStackTests.ClrStack_ReportsInterpretedFrames` preserves the interpreter crash debuggee and `[InterpreterFrame:]` stack assertions, gated on `SOS_TEST_INTERPRETER=true`. |
| `LineNums.script` | Retired | `ClrStackLinesTests` checks source file/line behavior and `PrintExceptionTests` checks exception structure/data across the matrix. |
| `MiniDumpLocalVarLookup.script` | Retired | `ClrStackArgsLocalsTests.ClrStack_ICorDebugLocalsFromMiniDump` runs `clrstack -i -l` against Core Mini dumps across supported hosts and verifies the named `localInt` value from the deterministic args/locals scenario. |
| `NestedExceptionTest.script` | Retired | `PrintExceptionTests` verifies exact outer/inner types, messages, HResults, `-nested`, `-lines`, frame data, and inner-address round-trip across live and dump rows. `LiveBpmdTests`, `ClrThreadsTests`, the stack tests, and `DiagnosticCommandTests.Clrma_ReportsCurrentExceptionChain` cover the breakpoint, thread, stack, and CLRMA paths. |
| `OtherCommands.script` | Retired | Its broad command set is split across object, module, domain, heap, runtime, memory, code-info, and diagnostic test classes with structured round-trips. `LiveBpmdTests` covers method and source-line breakpoints plus `-clearall`, and `DiagnosticCommandTests.DumpLog_DumpsStressLog` preserves stress-log dumping on an isolated target. |
| `Overflow.script` | Retired | `PrintExceptionTests.PrintException_StackOverflow` covers the flavor/live/dump matrix. It runs `clrthreads -managedexception`, verifies the stack-overflow exception object/type and empty message/inner exception where available, and asserts the expected no-current-exception result for Windows live targets. SingleFile and Framework dumps retain the legacy exclusions for [#2515](https://github.com/dotnet/diagnostics/issues/2515) and [#5757](https://github.com/dotnet/diagnostics/issues/5757). |
| `Reflection.script` | Retired | Existing `PrintExceptionTests.PrintException_ReflectionInnerException` checks outer/inner exception types, messages, HResults, nested output, and caller source annotations. Generic stack/thread coverage is not duplicated on this target, and no new assertions are added. |
| `SimpleThrow.script` | Retired | `PrintExceptionTests.PrintException_NoInnerException` verifies the exact exception type, message, HResult, no-inner state, generated frame, `-nested`, and `-lines` output across live and dump rows. `ClrThreadsTests` and the stack tests cover the remaining thread and managed-stack behavior. |
| `StackAndOtherTests.script` | Retired | `RuntimeInfoTests`, the `ClrStack*Tests` classes, `StackInspectionTests`, `CodeInfoTests`, `DumpIlTests`, `ClrUTests`, `ModuleResolveTests`, `ClrThreadsTests`, and `DiagnosticCommandTests` cover its runtime, stack, code, symbol, thread, and native CLRMA paths with stronger focused assertions. |
| `StackTests.script` | Retired | `ClrStackTests`, `ClrStackFullTests`, `ClrStackArgsLocalsTests`, `ClrStackICorDebugTests`, `StackInspectionTests`, and `RuntimeInfoTests` replace shape-only checks with tables, address round-trips, exact argument/local values, verified stack-root objects, and native/managed frame checks. |
| `StackTraceFaultingExceptionFrame.script` | Retired | Exception and ordinary stack data are covered; no new assertion requires the synthetic `[FaultingExceptionFrame: ...]` row. |
| `StackTraceSoftwareExceptionFrame.script` | Retired | Exception and ordinary stack data are covered; no new assertion requires the synthetic `[SoftwareExceptionFrame: ...]` row. |
| `TaskNestedException.script` | Retired | `PrintExceptionTests.PrintException_TaskExceptionChain` follows `AggregateException -> FormatException -> InvalidOperationException` addresses, checks messages, ordered task/caller/throw frames and source lines, and requires no further inner exception across live and Heap/Mini dump rows. The original sources and separately built library are included in the modern payload; the app project moves to the standard debuggee-folder location. |
| `TestExtensions.script` | Removed | Runtime extension loading was removed in favor of explicit registration. Command inventory, composition, and filtered dispatch are covered by `CommandRegistryTests` and `CommandServiceTests`. |
| `ThreadApartment.script` | Retired | `ClrThreadsTests.ClrThreads_ReportsApartmentStates` identifies the named STA/MTA workers in `clrstack -all`, matches their OS thread IDs to `clrthreads`, and asserts each worker's expected apartment on Windows. |
| `VarargPInvokeInteropMD.script` | Retired | `VarargPInvokeTests.VarargPInvoke_ReportsInteropMethodAndDisassemblesStub` retains the debuggee and Windows/CDB live Core/SingleFile coverage, including the x86 exclusion (#5883). It stops at native `msvcrt!printf`, verifies the vararg `InlinedCallFrame` and exact IL-stub signature, resolves the stub IP with `ip2md`, and checks structured native disassembly with and without `clru -il`, including the absence of IL-read errors. |
| `WebApp.script` | Retired | `AspWebAppTests` captures a self-contained ASP.NET single-file app at a deterministic request stop. Single-file is intentional: it carries the matching ASP.NET runtime in the SOS payload without separately provisioning `Microsoft.AspNetCore.App` on Helix. It verifies the ASP.NET worker frame, current-thread and all-thread stack variants, modules, threads, registers, parallel stacks, timers, heap statistics, runtime listing, and `dumpasync` behavior across CDB and dotnet-dump. |

The focused gaps fixed in this review are the `dumpstack -EE` variant and
`dumpstackobjects -verify`. Both now reuse the deterministic args/locals
scenario and require its uniquely typed argument and local objects or managed
frames, rather than only checking generic output shape.
The remaining gaps require purpose-built targets, Mini-dump policy, or
platform-specific debugger sequencing and are not appropriate baseline-harness
refactors.

## Product mutation experiment

### Selection

A fresh Copilot session performed selection independently from the harness
implementation. It formed eligible candidate IDs from real SOS product output
behaviors with assertions in both suites, excluding harness-only defects and
sites unavailable on macOS arm64. With seed
`0x40ccc0262a199a15`, it sorted candidates by:

```text
SHA256(seed + NUL + candidate-id)
```

and selected the first five:

1. `dumpmt-type-name`
2. `clrstack-frame-limit`
3. `ip2md-methoddesc`
4. `dumparray-element-count`
5. `printexception-hresult`

Each mutation was made in the historical native [`src/SOS/Strike/strike.cpp`](https://github.com/dotnet/diagnostics/blob/6af4ee4ccef5899e38e4a0f522b38ec0c850c612/src/SOS/Strike/strike.cpp), native SOS was rebuilt,
and the mutated `libsos.dylib` was staged beside the repository-built
dotnet-dump. Mutations were tested one at a time and restored before the next.
None is part of the final diff.

### Host constraint and comparison validity

On this macOS arm64 machine, the unchanged legacy test driver enters mandatory
live/native LLDB phases that crash before reaching the script assertions. For
this experiment only, an uncommitted adapter selected one Core runtime row and
skipped those LLDB phases while leaving the legacy scripts, dotnet-dump
commands, dumps, and regex assertions unchanged. The corresponding new tests
were narrowed to Core, dotnet-dump, dump, workstation GC, Heap, and legacy DAC.
This compares the same repository-built SOS backend and equivalent product
behavior, without treating an environmental LLDB crash as mutation detection.

The unmodified legacy probes passed before mutation. Final baseline runs of the
new probes pass after all mutations are restored.

### Results

| Mutation | Temporary product defect | Legacy result | New result | Assessment |
| --- | --- | --- | --- | --- |
| `dumpmt-type-name` | Force `dumpmt`'s type name to print `<unknown>`. | `OtherCommands` failed because `Name: SymbolTestApp.Program` disappeared. | `DumpObj_Mt_Class_Md_Chain` failed because `ThinLockMarker` became `<unknown>`. | Equal detection; new test uses a deterministic named marker and command round-trip. |
| `clrstack-frame-limit` | Make `clrstack -c N` emit one extra frame. | `ClrStackWithNumberOfFrames` failed its output-line cardinality regex. | `ClrStack_FrameCount` failed all four selected targets; for `-c 1`, expected 1 row and observed 2. | Equal detection, with clearer new diagnostics and multi-target evidence. |
| `ip2md-methoddesc` | Print `pMD + 1` in the `ip2md` MethodDesc field. | `OtherCommands` failed its downstream code-size/method-info assertion after consuming the bad address. | `Ip2md_ResolvesJittedMethodWithSource` failed directly: expected `4535571072`, actual `4535571073`. | Equal detection; the new failure localizes the corrupted field. |
| `dumparray-element-count` | Report `dwNumComponents + 1` from `dumparray`. | `ConcurrentDictionaries` failed `Number of elements 4`. | `DumpArray_StructureStartLengthDetails` failed: expected 8, actual 9. | Equal detection; the new test also checks rank, type, listed rows, slicing, and details. |
| `printexception-hresult` | Report `HResult + 1`. | `NestedExceptionTest` failed `HResult: 80131509`. | `PrintException_Data` failed: expected `0x80131509`, actual `0x8013150a`. | Equal detection; the new test parses the field as a typed `UInt32`. |

All five new probes were at least as effective as the corresponding legacy
probe: every defect detected by a legacy assertion was also detected by the new
test, usually at a more specific field or row.
