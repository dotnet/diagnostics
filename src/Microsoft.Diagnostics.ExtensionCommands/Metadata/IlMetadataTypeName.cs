// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System.Reflection.Metadata;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class IlMetadataTypeName(IMetaDataImport metadata) : SosMetadataTypeName(metadata)
{
    protected override char NestedTypeSeparator => '/';

    protected override string FormatTypeKeyword(byte rawTypeKind) => (SignatureTypeKind)rawTypeKind switch
    {
        SignatureTypeKind.Class => "class ",
        SignatureTypeKind.ValueType => "valuetype ",
        _ => "",
    };

    protected override string FormatTypeDefinition(string typeName, uint enclosingType, int depth) =>
        IsNilToken(enclosingType) ? $"[*]{typeName}" : FormatNestedType(enclosingType, typeName, depth);

    protected override string FormatTypeReference(string typeName, uint resolutionScope, int depth)
    {
        if (IsNilToken(resolutionScope))
        {
            return $"[*]{typeName}";
        }
        return GetHandleKind(resolutionScope) switch
        {
            HandleKind.AssemblyReference when Metadata is IMetaDataAssemblyImport assemblyImport &&
                assemblyImport.TryGetAssemblyRefProps(resolutionScope, out string? assemblyName) =>
                $"[{assemblyName}]{typeName}",
            HandleKind.ModuleReference when Metadata.TryGetModuleRefProps(resolutionScope, out string? moduleName) =>
                $"[.module {moduleName}]{typeName}",
            HandleKind.TypeReference or HandleKind.TypeDefinition =>
                FormatNestedType(resolutionScope, typeName, depth),
            _ => typeName,
        };
    }
}
