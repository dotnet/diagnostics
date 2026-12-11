// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using SOS.Hosting;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "gcinfo", Help = "Displays JIT GC encoding for a method.")]
public sealed class GCInfoCommand(
    IServiceProvider services,
    RuntimeWrapper runtime,
    IRuntime runtimeInfo,
    ITarget target,
    IMemoryService memory)
    : SosDacCommandBase(services, runtime)
{
    [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Display debugger markup and links.")]
    public bool DmlEnabled { get; set; }

    [Option<bool>(Name = "-legacy", Help = "Force legacy raw GC info decoding instead of ISOSDacInterface18.")]
    public bool Legacy { get; set; }

    [Argument<string>(Name = "address", Help = "MethodDesc address or JITted code IP.")]
    public string? Address { get; set; }

    public override unsafe void Invoke()
    {
        if (WarnIfMinidumpSafeMode())
        {
            return;
        }

        if (string.IsNullOrEmpty(Address) || !TryParseAddressOrExpression(Address, out ulong startAddress))
        {
            throw new DiagnosticsException($"Invalid MethodDesc or IP address: {Address}");
        }

        bool upperCase = target.OperatingSystem == OSPlatform.Windows;
        ClrDataAddress startDac = AsDacAddress(startAddress);

        DacpMethodDescData mdData = default;
        if (Dac.GetMethodDescData(startDac, 0, &mdData, 0, null, null) != 0)
        {
            ClrDataAddress fromIp = default;
            if (Dac.GetMethodDescPtrFromIP(startDac, &fromIp) != 0 ||
                fromIp == 0 ||
                Dac.GetMethodDescData(fromIp, 0, &mdData, 0, null, null) != 0)
            {
                WriteLine($"{FormatDacAddress(startAddress, memory.PointerSize, upperCase)} is not a valid MethodDesc");
                return;
            }
        }

        if (mdData.bHasNativeCode == 0)
        {
            WriteLine("No GC info available");
            return;
        }

        DacpCodeHeaderData codeHeader = default;
        if (Dac.GetCodeHeaderData(startDac, &codeHeader) != 0 &&
            Dac.GetCodeHeaderData(mdData.NativeCodeAddr, &codeHeader) != 0)
        {
            WriteLine($"entry point {FormatDacAddress(mdData.NativeCodeAddr, memory.PointerSize, upperCase)}");
            WriteLine("Unable to get codeHeader information");
            return;
        }

        WriteLine($"entry point {FormatDacAddress(codeHeader.MethodStart, memory.PointerSize, upperCase)}");
        if (codeHeader.JITType == JitTypes.TYPE_UNKNOWN)
        {
            WriteLine("unknown Jit");
            return;
        }
        else if (codeHeader.JITType == JitTypes.TYPE_JIT)
        {
            WriteLine("Normal JIT generated code");
        }
        else if (codeHeader.JITType == JitTypes.TYPE_PJIT)
        {
            WriteLine("preJIT generated code");
        }

        WriteLine($"GC info {FormatDacAddress(codeHeader.GCInfo, memory.PointerSize, upperCase)}");

        if (!Legacy)
        {
            int hr = GCInfoData.TryCreateFromInterface18(Dac, target.Architecture, codeHeader.MethodStart, out GCInfoData? gcInfo);
            if (hr == HResult.S_OK && gcInfo is not null)
            {
                GCInfoFormatter.Write(Console, target.Architecture, gcInfo);
                return;
            }
            if (hr != HResult.S_FALSE)
            {
                WriteLine($"Failed to retrieve GC info through DAC interfaces: {hr:x8}");
                return;
            }
        }

        ulong methodSize = codeHeader.MethodSize;
        if (methodSize > ((ulong)int.MaxValue - 40) / 2)
        {
            WriteLine("<integer overflow>");
            return;
        }

        int tableSize = (int)(methodSize * 2 + 40);
        byte[] table = new byte[tableSize];
        ulong gcInfoTargetAddr = AsTargetAddress(codeHeader.GCInfo);
        if (!memory.ReadMemory(gcInfoTargetAddr, table, out int bytesRead) || bytesRead == 0)
        {
            WriteLine($"Could not read memory {FormatDacAddress(codeHeader.GCInfo, memory.PointerSize, upperCase)}");
            return;
        }

        uint gcInfoVersion = runtimeInfo.RuntimeVersion?.Major switch
        {
            >= 11 => 5,
            >= 10 => 4,
            _ => 3,
        };

        RawGCInfoDecoder.Dump(Console, target.Architecture, table.AsSpan(0, bytesRead), gcInfoVersion);
    }
}
