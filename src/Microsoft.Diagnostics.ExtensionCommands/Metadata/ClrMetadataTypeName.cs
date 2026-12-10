// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System.Reflection.Metadata;
using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class ClrMetadataTypeName(IMetaDataImport metadata) : SosMetadataTypeName(metadata)
{
    protected override char NestedTypeSeparator => '+';

    protected override string FormatTypeDefinition(string typeName, uint enclosingType, int depth) =>
        IsNilToken(enclosingType) ? typeName : FormatNestedType(enclosingType, typeName, depth);

    protected override string FormatTypeReference(string typeName, uint resolutionScope, int depth) =>
        !IsNilToken(resolutionScope) && GetHandleKind(resolutionScope) == HandleKind.TypeReference
            ? FormatNestedType(resolutionScope, typeName, depth)
            : typeName;
}
