// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

[Command(Name = "dumpassembly", Aliases = new[] { "DumpAssembly" }, Help = "Displays details about an assembly.")]
public sealed class DumpAssemblyCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IModuleService modules, ITarget target) : SosDacCommandBase(services, runtime)
{
    private bool ForceDml => DmlEnabled && target.Host.HostType == HostType.DbgEng;

    [Argument<string>(Name = "address", Help = "Assembly address in hexadecimal or a debugger expression.")]
    public string? Address { get; set; }

    [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
    public bool DmlEnabled { get; set; }

    public override unsafe void Invoke()
    {
        if (WarnIfMinidumpSafeMode())
        {
            return;
        }

        if (!TryParseAddressOrExpression(Address, out ulong address) || address == 0)
        {
            throw new DiagnosticsException($"Invalid Assembly {Address}");
        }

        int pointerSize = memory.PointerSize;
        address = AsDacAddress(address);

        DacpAssemblyData assembly = default;
        if (Dac.GetAssemblyData(0, address, &assembly) != 0)
        {
            throw new DiagnosticsException("Fail to fill Assembly");
        }

        Write("Parent Domain:      ");
        WriteDacAddressLink(Console, assembly.ParentDomain, pointerSize, "DumpDomain", ForceDml);
        WriteLine();

        WriteLine("Name:               {0}", Dac.GetAssemblyName(address) ?? "Unknown");

        if (assembly.AssemblySecDesc != 0)
        {
            WriteLine("SecurityDescriptor: {0}", FormatDacAddress(assembly.AssemblySecDesc, pointerSize));
        }
        WriteLine("  Module");
        if (assembly.ModuleCount == 0)
        {
            return;
        }

        ClrDataAddress[] moduleAddresses = new ClrDataAddress[assembly.ModuleCount];
        if (Dac.GetAssemblyModuleList(assembly.AssemblyPtr, assembly.ModuleCount, moduleAddresses, null) != 0)
        {
            throw new DiagnosticsException("Unable to get array of Modules");
        }

        foreach (ulong module in moduleAddresses)
        {
            Console.CancellationToken.ThrowIfCancellationRequested();
            Write("  ");
            WriteDacAddressLink(Console, module, pointerSize, "DumpModule", ForceDml);
            DacpModuleData data = default;
            string path = Dac.GetModuleData(module, &data) == 0
                ? Dac.GetModuleName(data, modules, target.OperatingSystem, pointerSize) ?? (data.isReflection != 0 ? "Dynamic Module" : "Unknown Module")
                : "Request module data FAILED";
            WriteLine(pointerSize == 4 ? $"            {path}" : $"    {path}");
        }
    }
}
