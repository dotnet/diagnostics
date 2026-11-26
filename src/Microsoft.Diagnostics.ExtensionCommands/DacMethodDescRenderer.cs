// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class DacMethodDescRenderer(ISOSDacInterface dac, IConsoleService console, int pointerSize, bool windows, Version runtimeVersion, bool dml)
    {
        private const int MaxVersions = 10;

        internal unsafe void Write(ClrDataAddress methodDesc, ClrDataAddress requestedIp = default)
        {
            DacpMethodDescData data = default;
            Span<DacpReJitData> reverted = stackalloc DacpReJitData[MaxVersions];
            uint count = 0;
            fixed (DacpReJitData* buffer = reverted)
            {
                if (dac.GetMethodDescData(methodDesc, requestedIp, &data, MaxVersions, buffer, &count) != 0)
                {
                    console.WriteLine($"{Pointer(methodDesc)} is not a MethodDesc");
                    return;
                }
            }

            Span<char> name = stackalloc char[1024];
            fixed (char* buffer = name)
            {
                console.WriteLine($"Method Name:          {(dac.GetMethodDescName(data.MethodDescPtr, (uint)name.Length, buffer, null) == 0 ? ReadNullTerminatedString(name) : "UNKNOWN")}");
            }
            DacpMethodTableData mt = default;
            if (dac.GetMethodTableData(data.MethodTablePtr, &mt) >= 0)
            {
                WriteLink("Class:                ", mt.klass, "!DumpClass /d");
            }
            WriteLink("MethodTable:          ", data.MethodTablePtr, "!DumpMT /d");
            console.WriteLine($"mdToken:              {Pointer(data.MDToken)}");
            WriteLink("Module:               ", data.ModulePtr, "!DumpModule /d");
            console.WriteLine($"IsJitted:             {(data.bHasNativeCode != 0 ? "yes" : "no")}");
            WriteLink("Current CodeAddr:     ", data.NativeCodeAddr, "!U /d");
            console.WriteLine("Version History:");

            if (dac is ISOSDacInterface7 dac7)
            {
                int pendingId;
                DacpReJitData2 pending = default;
                if (dac7.GetPendingReJITID(data.MethodDescPtr, &pendingId) == 0 &&
                    dac7.GetReJITInformation(data.MethodDescPtr, pendingId, &pending) >= 0)
                {
                    console.WriteLine($"  ILCodeVersion:      {Pointer(pending.ilCodeVersionNodePtr)} (pending)");
                    console.WriteLine($"  ReJIT ID:           {pendingId}");
                    WriteLink("  IL Addr:            ", pending.il, "!DumpIL /i");
                }
            }

            WriteVersion(data.MethodDescPtr, data.rejitDataCurrent.rejitID);
            bool showRequested = data.rejitDataRequested.rejitID != 0 && data.rejitDataRequested.rejitID != data.rejitDataCurrent.rejitID;
            foreach (DacpReJitData version in reverted[..(int)Math.Min(count, MaxVersions)])
            {
                WriteVersion(data.MethodDescPtr, version.rejitID);
                showRequested &= data.rejitDataRequested.rejitID != version.rejitID;
            }
            if (showRequested)
            {
                WriteVersion(data.MethodDescPtr, data.rejitDataRequested.rejitID);
            }
            if (count >= MaxVersions)
            {
                console.WriteLine("    (... possibly more reverted versions ...)");
            }
        }

        private unsafe void WriteVersion(ClrDataAddress methodDesc, ClrDataAddress rejitId)
        {
            if (dac is not ISOSDacInterface5 dac5)
            {
                return;
            }
            int id = unchecked((int)(ulong)rejitId);
            DacpReJitData2 info = default;
            if (dac is ISOSDacInterface7 dac7 && dac7.GetReJITInformation(methodDesc, id, &info) < 0)
            {
                info = default;
            }
            DacpTieredVersionData[] versions = new DacpTieredVersionData[MaxVersions];
            int count;
            if (dac5.GetTieredVersions(methodDesc, id, versions, versions.Length, &count) < 0)
            {
                return;
            }
            console.WriteLine($"  ILCodeVersion:      {Pointer(info.ilCodeVersionNodePtr)}");
            console.WriteLine($"  ReJIT ID:           {id}");
            WriteLink("  IL Addr:            ", info.il, "!DumpIL /i");

            bool legacyTiers = runtimeVersion?.Major < 3;
            if (legacyTiers)
            {
                console.WriteLine("Code Version History:");
            }
            for (int i = Math.Min(versions.Length, count) - 1; i >= 0; i--)
            {
                DacpTieredVersionData version = versions[i];
                WriteLink("     CodeAddr:           ", version.nativeCodeAddr, "!U /d", $"  ({GetTierName(version.optimizationTier, legacyTiers)})");
                console.WriteLine($"     NativeCodeVersion:  {Pointer(version.nativeCodeVersionNodePtr)}");
            }
        }

        private static string GetTierName(DacpTieredVersionData.OptimizationTier tier, bool legacy) => legacy
            ? (int)tier switch
            {
                0 => "Non-Tiered",
                1 => "Tier 0",
                2 => "Tier 1",
                _ => "Unknown Tier"
            }
            : tier switch
            {
                DacpTieredVersionData.OptimizationTier.MinOptJitted => "MinOptJitted",
                DacpTieredVersionData.OptimizationTier.Optimized => "Optimized",
                DacpTieredVersionData.OptimizationTier.QuickJitted => "QuickJitted",
                DacpTieredVersionData.OptimizationTier.OptimizedTier1 => "OptimizedTier1",
                DacpTieredVersionData.OptimizationTier.OptimizedTier1OSR => "OptimizedTier1OSR",
                DacpTieredVersionData.OptimizationTier.ReadyToRun => "ReadyToRun",
                DacpTieredVersionData.OptimizationTier.QuickJittedInstrumented => "QuickJitted + Instrumented",
                DacpTieredVersionData.OptimizationTier.OptimizedTier1Instrumented => "OptimizedTier1 + Instrumented",
                _ => "Unknown Tier"
            };

        private string Pointer(ulong address) => FormatDacAddress(address, pointerSize, upperCase: windows);

        private void WriteLink(string label, ulong address, string command, string suffix = "")
        {
            string value = FormatDacAddress(address, pointerSize);
            console.Write(label);
            console.WriteDmlExec(value, dml ? $"{command} {value}" : null, forceDml: dml);
            console.WriteLine(suffix);
        }
    }
}
