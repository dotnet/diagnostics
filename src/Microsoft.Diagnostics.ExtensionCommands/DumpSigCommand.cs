// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumpsig", Aliases = new[] { "DumpSig" }, Help = "Dumps the signature of a method or field.")]
    [Command(Name = "dumpsigelem", Aliases = new[] { "DumpSigElem" }, DefaultOptions = "--single-element", Help = "Dumps a single element of a signature object.")]
    public sealed class DumpSigCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host, ITarget target)
        : SosDacCommandBase(services, runtime)
    {
        [Option<bool>(Name = "--single-element", Help = "Dumps a single element of a signature object.")]
        public bool SingleElement { get; set; }

        [Argument<string>(Name = "sigaddr", Help = "Signature address in hexadecimal or a debugger expression.")]
        public string? SignatureAddress { get; set; }

        [Argument<string>(Name = "moduleaddr", Help = "Optional module address used to resolve signature type tokens.")]
        public string? ModuleAddress { get; set; }

        public override void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (SignatureAddress is null)
            {
                string prefix = host.HostType == HostType.DbgEng ? "!" : "";
                string command = SingleElement ? "dumpsigelem" : "dumpsig";
                throw new DiagnosticsException($"{prefix}{command} <sigaddr> [<moduleaddr>]?");
            }
            if (!TryParseAddressOrExpression(SignatureAddress, out ulong address) || address == 0)
            {
                throw new DiagnosticsException($"Invalid parameter {SignatureAddress}");
            }

            IMetaDataImport? metadata = null;
            if (ModuleAddress is not null)
            {
                if (!TryParseAddressOrExpression(ModuleAddress, out ulong module))
                {
                    throw new DiagnosticsException($"Invalid parameter {ModuleAddress}");
                }
                if (module != 0 && !Dac.TryGetMetaDataImport(ToClrDataAddress(module, memory.PointerSize), out metadata))
                {
                    string value = DacCommandHelpers.FormatDacAddress(module, memory.PointerSize, upperCase: target.OperatingSystem == OSPlatform.Windows);
                    WriteLine($"Unable to get IMetaDataImport for module {value}");
                }
            }

            SosSignatureDecoder decoder = new(memory, address, metadata is null ? null : token => ResolveTypeToken(metadata, token),
                methodTable => Dac.GetMethodTableName(AsDacAddress(methodTable)), Console.CancellationToken);
            WriteLine(SingleElement ? decoder.ReadElement() : decoder.ReadSignature());
        }

        private static string? ResolveTypeToken(IMetaDataImport metadata, uint token) =>
            (HandleKind)(token >> 24) switch
            {
                HandleKind.TypeDefinition when metadata.TryGetTypeDefProps(token, out string? defName, out _) => defName,
                HandleKind.TypeReference when metadata.TryGetTypeRefProps(token, out string? refName, out _) => refName,
                _ => null,
            };
    }
}
