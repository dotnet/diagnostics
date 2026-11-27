// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    public abstract class SosSignatureCommandBase : SosDacCommandBase
    {
        private readonly IMemoryService _memory;
        private readonly IHost _host;

        private protected SosSignatureCommandBase(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host)
            : base(services, runtime)
        {
            _memory = memory;
            _host = host;
        }

        [Argument<string>(Name = "sigaddr", Help = "Signature address in hexadecimal or a debugger expression.")]
        public string SignatureAddress { get; set; }

        [Argument<string>(Name = "moduleaddr", Help = "Optional module address used to resolve signature type tokens.")]
        public string ModuleAddress { get; set; }

        private protected void WriteSignature(string command, bool singleElement)
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (SignatureAddress is null)
            {
                string prefix = _host.HostType == HostType.DbgEng ? "!" : "";
                throw new DiagnosticsException($"{prefix}{command} <sigaddr> [<moduleaddr>]?");
            }
            if (!TryParseAddressOrExpression(SignatureAddress, out ulong address) || address == 0)
            {
                throw new DiagnosticsException($"Invalid parameter {SignatureAddress}");
            }

            IMetaDataImport metadata = null;
            if (ModuleAddress is not null)
            {
                if (!TryParseAddressOrExpression(ModuleAddress, out ulong module))
                {
                    throw new DiagnosticsException($"Invalid parameter {ModuleAddress}");
                }
                if (module != 0)
                {
                    DacComNullableByRef<IXCLRDataModule> output = new(isNullRef: false);
                    if (Dac.GetModule(ToClrDataAddress(module, _memory.PointerSize), output) >= 0)
                    {
                        metadata = output.Interface as IMetaDataImport;
                    }
                    if (metadata is null)
                    {
                        string value = DacCommandHelpers.FormatDacAddress(module, _memory.PointerSize, upperCase: OperatingSystem.IsWindows());
                        WriteLine($"Unable to get IMetaDataImport for module {value}");
                    }
                }
            }

            SosSignatureDecoder decoder = new(_memory, address, metadata is null ? null : token => ResolveTypeToken(metadata, token),
                methodTable => DacCommandHelpers.GetMethodTableName(Dac, ToClrDataAddress(methodTable, _memory.PointerSize)), Console.CancellationToken);
            WriteLine(singleElement ? decoder.ReadElement() : decoder.ReadSignature());
        }

        private static unsafe string ResolveTypeToken(IMetaDataImport metadata, uint token)
        {
            Span<char> name = stackalloc char[1024];
            name.Clear();
            fixed (char* buffer = name)
            {
                int hr = (token >> 24) == 2
                    ? metadata.GetTypeDefProps(token, buffer, (uint)name.Length, null, null, null)
                    : metadata.GetTypeRefProps(token, null, buffer, (uint)name.Length, null);
                return hr >= 0 ? DacCommandHelpers.ReadNullTerminatedString(name) : null;
            }
        }
    }
}
