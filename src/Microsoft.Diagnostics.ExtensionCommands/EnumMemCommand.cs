// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "enummem", Help = "ICLRDataEnumMemoryRegions.EnumMemoryRegions test command.")]
public sealed partial class EnumMemCommand(
    IServiceProvider services,
    RuntimeWrapper runtime,
    IMemoryService memory)
    : SosDacCommandBase(services, runtime)
{
    [Flags]
    private enum MiniDumpType : uint
    {
        WithDataSegs = 0x00000001,
        WithHandleData = 0x00000004,
        WithUnloadedModules = 0x00000020,
        WithPrivateReadWriteMemory = 0x00000200,
        WithFullMemoryInfo = 0x00000800,
        WithThreadInfo = 0x00001000,
        WithTokenInformation = 0x00040000,
    }

    private const MiniDumpType DefaultMiniDumpFlags =
        MiniDumpType.WithPrivateReadWriteMemory |
        MiniDumpType.WithDataSegs |
        MiniDumpType.WithHandleData |
        MiniDumpType.WithUnloadedModules |
        MiniDumpType.WithFullMemoryInfo |
        MiniDumpType.WithThreadInfo |
        MiniDumpType.WithTokenInformation;

    private const ulong PageSize = 0x1000;
    private const int OperationCanceledHr = unchecked((int)0x8013153B);

    [Option<string>(Name = "--mode", Aliases = new[] { "-m" }, Help = "Enumeration mode: mini (default), heap, triage, or heap2.")]
    public string? Mode { get; set; }

    [Option<bool>(Name = "--summary", Aliases = new[] { "-s" }, Help = "Display a summary of enumerated regions, total bytes, and invalid regions.")]
    public bool Summary { get; set; }

    public override unsafe void Invoke()
    {
        CLRDataEnumMemoryFlags clrFlags = ParseMode(Mode);

        if (Dac is not ICLRDataEnumMemoryRegions enumMemoryRegions)
        {
            Console.WriteLineError("ICLRDataEnumMemoryRegions is not supported by the current DAC.");
            return;
        }

        EnumMemoryCallback callback = new(Console, memory, log: false, validate: true);
        void* callbackPtr = ComInterfaceMarshaller<ICLRDataEnumMemoryRegionsCallback>.ConvertToUnmanaged(callback);
        try
        {
            int hr = enumMemoryRegions.EnumMemoryRegions(callbackPtr, (uint)DefaultMiniDumpFlags, clrFlags);
            if (hr < 0)
            {
                Console.WriteLineError($"EnumMemoryRegions FAILED {hr:x8}");
                return;
            }

            if (Summary)
            {
                WriteLine($"Enumerated {callback.RegionCount} regions ({callback.TotalBytes} bytes, {callback.InvalidRegionCount} invalid).");
            }
        }
        finally
        {
            ComInterfaceMarshaller<ICLRDataEnumMemoryRegionsCallback>.Free(callbackPtr);
        }
    }

    private static CLRDataEnumMemoryFlags ParseMode(string? mode)
    {
        if (string.IsNullOrEmpty(mode))
        {
            return CLRDataEnumMemoryFlags.CLRDATA_ENUM_MEM_DEFAULT;
        }
        return mode.ToLowerInvariant() switch
        {
            "default" or "mini" => CLRDataEnumMemoryFlags.CLRDATA_ENUM_MEM_MINI,
            "heap" => CLRDataEnumMemoryFlags.CLRDATA_ENUM_MEM_HEAP,
            "triage" => CLRDataEnumMemoryFlags.CLRDATA_ENUM_MEM_TRIAGE,
            "heap2" => CLRDataEnumMemoryFlags.CLRDATA_ENUM_MEM_HEAP2,
            _ => throw new DiagnosticsException($"Unknown mode '{mode}'. Expected mini, heap, triage, or heap2."),
        };
    }

    [GeneratedComInterface]
    [Guid("BCDD6908-BA2D-4EC5-96CF-DF4D5CDCB4A4")]
    internal partial interface ICLRDataEnumMemoryRegionsCallback
    {
        [PreserveSig]
        int EnumMemoryRegion(ClrDataAddress address, uint size);
    }

    [GeneratedComInterface]
    [Guid("F315248D-8B79-49DB-B184-37426559F703")]
    internal unsafe partial interface ICLRDataLoggingCallback
    {
        [PreserveSig]
        int LogMessage(byte* message);
    }

    [GeneratedComClass]
    internal sealed partial class EnumMemoryCallback(IConsoleService console, IMemoryService memory, bool log, bool validate)
        : ICLRDataEnumMemoryRegionsCallback, ICLRDataLoggingCallback
    {
        public ulong RegionCount { get; private set; }

        public ulong TotalBytes { get; private set; }

        public ulong InvalidRegionCount { get; private set; }

        public int EnumMemoryRegion(ClrDataAddress address, uint size)
        {
            RegionCount++;
            TotalBytes += size;
            ulong targetAddress = ToTargetAddress(address, memory.PointerSize);
            if (log)
            {
                console.WriteLine($"{targetAddress:x16} {size:x8}");
            }
            if (validate)
            {
                ulong start = targetAddress;
                ulong numberPages = (size + PageSize - 1) / PageSize;
                Span<byte> buffer = stackalloc byte[1];
                for (ulong p = 0; p < numberPages; p++, start += PageSize)
                {
                    if (!memory.ReadMemory(start, buffer, out int bytesRead) || bytesRead < 1)
                    {
                        InvalidRegionCount++;
                        console.WriteLine($"Invalid: {targetAddress:x16} {size:x8} start {start:x16}");
                        break;
                    }
                }
            }
            return console.CancellationToken.IsCancellationRequested ? OperationCanceledHr : 0;
        }

        public unsafe int LogMessage(byte* message)
        {
            if (message is not null)
            {
                string? text = Marshal.PtrToStringUTF8((nint)message);
                if (text is not null)
                {
                    console.Write(text);
                }
            }
            return console.CancellationToken.IsCancellationRequested ? OperationCanceledHr : 0;
        }
    }
}
