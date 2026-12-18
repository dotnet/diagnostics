// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.DataContractReader.Legacy.DACEHInfo.EHClauseType;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class EHInfoInterleaver : IDisassemblyInterleaver
{
    private readonly ISOSDacInterface _dac;
    private readonly Architecture _architecture;
    private readonly List<DACEHInfo> _clauses;

    private EHInfoInterleaver(ISOSDacInterface dac, Architecture architecture, List<DACEHInfo> clauses)
    {
        _dac = dac;
        _architecture = architecture;
        _clauses = clauses;
    }

    public static unsafe bool TryCreate(
        ISOSDacInterface dac,
        Architecture architecture,
        ClrDataAddress methodStart,
        CancellationToken cancellationToken,
        [NotNullWhen(true)] out EHInfoInterleaver? interleaver)
    {
        ClauseCollector collector = new(cancellationToken);
        GCHandle handle = GCHandle.Alloc(collector);
        int hr;
        try
        {
            hr = dac.TraverseEHInfo(methodStart, &CollectClause, (void*)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        if (collector.Error is not null)
        {
            ExceptionDispatchInfo.Throw(collector.Error);
        }
        if (hr != 0)
        {
            interleaver = null;
            return false;
        }
        interleaver = new EHInfoInterleaver(dac, architecture, collector.Clauses);
        return true;
    }

    public void WriteBeforeInstruction(IConsoleService console, ulong address, ulong regionOffset, ulong methodOffset) =>
        FormatForDisassembly(console, regionOffset);

    public void WriteAfterRegion(IConsoleService console, ulong endRegionOffset, ulong endMethodOffset) =>
        FormatForDisassembly(console, endRegionOffset);

    private void FormatForDisassembly(IConsoleService console, ulong offset)
    {
        // Print END tags in forward order (cloned finally clauses first, matching SOSEHInfo::FormatForDisassembly).
        for (int i = 0; i < _clauses.Count; i++)
        {
            DACEHInfo cur = _clauses[i];
            if (IsClonedFinally(cur) && offset == cur.handlerEndOffset)
            {
                console.WriteLine($"EHHandler {i}: CLONED FINALLY END");
            }
        }

        for (int i = 0; i < _clauses.Count; i++)
        {
            DACEHInfo cur = _clauses[i];
            if (cur.isDuplicateClause != 0)
            {
                continue;
            }
            if (offset == cur.tryEndOffset)
            {
                console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} CLAUSE END");
            }
            if (offset == cur.handlerEndOffset)
            {
                console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} HANDLER END");
            }
        }

        // Print BEGIN tags in reverse order (least nested to most nested).
        for (int i = _clauses.Count - 1; i >= 0; i--)
        {
            DACEHInfo cur = _clauses[i];
            if (IsClonedFinally(cur) && offset == cur.handlerStartOffset)
            {
                console.WriteLine($"EHHandler {i}: CLONED FINALLY BEGIN");
            }
            if (cur.isDuplicateClause != 0)
            {
                continue;
            }
            if (offset == cur.tryStartOffset)
            {
                string? typeName = GetTypedClauseTypeName(cur);
                if (typeName is not null)
                {
                    console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} CLAUSE BEGIN catch({typeName}) ");
                }
                else
                {
                    console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} CLAUSE BEGIN");
                }
            }
            if (offset == cur.handlerStartOffset)
            {
                string? typeName = GetTypedClauseTypeName(cur);
                if (typeName is not null)
                {
                    console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} HANDLER BEGIN catch({typeName}) ");
                }
                else
                {
                    console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} HANDLER BEGIN");
                }
            }
            if (cur.clauseType == EHFilter && offset == cur.filterOffset)
            {
                console.WriteLine($"EHHandler {i}: {EHTypeName(cur.clauseType)} FILTER BEGIN");
            }
        }
    }

    private bool IsClonedFinally(DACEHInfo clause) =>
        _architecture is Architecture.X64 or Architecture.Arm64 &&
        clause.clauseType == EHFinally &&
        clause.isDuplicateClause != 0 &&
        clause.tryStartOffset.Equals(clause.tryEndOffset) &&
        clause.tryStartOffset.Equals(clause.handlerStartOffset);

    private string? GetTypedClauseTypeName(DACEHInfo clause)
    {
        if (clause.clauseType != EHTyped)
        {
            return null;
        }
        if (clause.isCatchAllHandler != 0)
        {
            return "...";
        }
        if (clause.moduleAddr == 0)
        {
            return _dac.GetMethodTableName(clause.mtCatch);
        }
        if (_dac.TryGetMetaDataImport(clause.moduleAddr, out IMetaDataImport? metadata))
        {
            try
            {
                return new ClrMetadataTypeName(metadata).Read(clause.tokCatch);
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException)
            {
                return null;
            }
        }
        return null;
    }

    private static string EHTypeName(DACEHInfo.EHClauseType clauseType) => clauseType switch
    {
        EHFault => "FAULT",
        EHFinally => "FINALLY",
        EHFilter => "FILTER",
        EHTyped => "TYPED",
        _ => "UNKNOWN",
    };

    private sealed class ClauseCollector(CancellationToken cancellationToken)
    {
        public readonly CancellationToken CancellationToken = cancellationToken;
        public readonly List<DACEHInfo> Clauses = [];
        public Exception? Error;
    }

    [UnmanagedCallersOnly]
    private static unsafe int CollectClause(uint index, uint count, DACEHInfo* clause, void* context)
    {
        ClauseCollector collector = (ClauseCollector)GCHandle.FromIntPtr((nint)context).Target!;
        if (collector.CancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        try
        {
            collector.Clauses.Add(*clause);
            return 1;
        }
        catch (Exception ex)
        {
            collector.Error = ex;
            return 0;
        }
    }
}
