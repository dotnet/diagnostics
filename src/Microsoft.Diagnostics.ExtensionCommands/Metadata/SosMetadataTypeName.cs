// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal abstract class SosMetadataTypeName(IMetaDataImport metadata) : ISignatureTypeProvider<string, int>
{
    private const int MaxNesting = 64;

    protected IMetaDataImport Metadata => metadata;

    protected abstract char NestedTypeSeparator { get; }

    internal unsafe string Read(uint token, int depth = 0)
    {
        if (depth >= MaxNesting)
        {
            throw new BadImageFormatException("Metadata type is nested too deeply.");
        }
        if (IsNilToken(token))
        {
            return "[*]";
        }
        switch (GetHandleKind(token))
        {
            case HandleKind.TypeDefinition:
                if (!metadata.TryGetTypeDefProps(token, out string typeDefName, out TypeAttributes attributes))
                {
                    throw new BadImageFormatException($"Invalid TypeDef token 0x{token:X8}.");
                }
                uint enclosingType = (attributes & TypeAttributes.VisibilityMask) >= TypeAttributes.NestedPublic &&
                    metadata.TryGetNestedClassProps(token, out uint owner)
                    ? owner
                    : 0;
                return FormatTypeDefinition(typeDefName, enclosingType, depth);
            case HandleKind.TypeReference:
                if (!metadata.TryGetTypeRefProps(token, out string typeRefName, out uint scope))
                {
                    throw new BadImageFormatException($"Invalid TypeRef token 0x{token:X8}.");
                }
                return FormatTypeReference(typeRefName, scope, depth);
            case HandleKind.TypeSpecification:
                byte* sig = null;
                uint sigLen = 0;
                if (metadata.GetTypeSpecFromToken(token, &sig, &sigLen) < 0 || sig is null || sigLen == 0)
                {
                    throw new BadImageFormatException($"Invalid TypeSpec token 0x{token:X8}.");
                }
                BlobReader blob = new(sig, (int)sigLen);
                return new SignatureDecoder<string, int>(this, metadataReader: null!, depth + 1).DecodeType(ref blob);
            default:
                throw new BadImageFormatException("Metadata token does not describe a type.");
        }
    }

    protected virtual string FormatTypeKeyword(byte rawTypeKind) => "";

    protected abstract string FormatTypeDefinition(string typeName, uint enclosingType, int depth);

    protected abstract string FormatTypeReference(string typeName, uint resolutionScope, int depth);

    protected string FormatNestedType(uint owner, string typeName, int depth) =>
        $"{Read(owner, depth + 1)}{NestedTypeSeparator}{typeName}";

    protected static bool IsNilToken(uint token) => (token & 0x00ffffff) == 0;

    protected static HandleKind GetHandleKind(uint token) => (HandleKind)(token >> 24);

    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => FormatTypeKeyword(rawTypeKind) + Read((uint)MetadataTokens.GetToken(handle));
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => FormatTypeKeyword(rawTypeKind) + Read((uint)MetadataTokens.GetToken(handle));
    public string GetTypeFromSpecification(MetadataReader reader, int depth, TypeSpecificationHandle handle, byte rawTypeKind) => Read((uint)MetadataTokens.GetToken(handle), depth);
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => $"{genericType}<{string.Join(",", typeArguments)}>";
    public string GetGenericMethodParameter(int depth, int index) => $"!!{index}";
    public string GetGenericTypeParameter(int depth, int index) => $"!{index}";
    public string GetSZArrayType(string elementType) => elementType + "[]";
    public string GetByReferenceType(string elementType) => elementType + "&";
    public string GetPointerType(string elementType) => elementType + "*";
    public string GetPinnedType(string elementType) => elementType + " pinned";
    public string GetFunctionPointerType(MethodSignature<string> signature) => "method METHOD";
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => $" mod {(isRequired ? "req" : "opt")} {modifier}{unmodifiedType}";

    public string GetArrayType(string elementType, ArrayShape shape)
    {
        if (shape.Rank is < 1 or > 32)
        {
            throw new BadImageFormatException("Invalid array rank in metadata type.");
        }
        if (shape.Rank == 1 && shape.Sizes.IsEmpty && shape.LowerBounds.IsEmpty)
        {
            return elementType + "[...]";
        }
        string[] dimensions = new string[shape.Rank];
        for (int i = 0; i < dimensions.Length; i++)
        {
            bool hasSize = i < shape.Sizes.Length;
            bool hasLowerBound = i < shape.LowerBounds.Length;
            int lowerBound = hasLowerBound ? shape.LowerBounds[i] : 0;
            if (hasSize && lowerBound == 0)
            {
                dimensions[i] = $"{shape.Sizes[i]}";
            }
            else if (hasLowerBound)
            {
                dimensions[i] = hasSize ? $"{lowerBound}...{lowerBound + shape.Sizes[i] - 1}" : $"{lowerBound}...";
            }
        }
        return $"{elementType}[{string.Join(",", dimensions)}]";
    }

    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
    {
        PrimitiveTypeCode.Void => "void",
        PrimitiveTypeCode.Boolean => "bool",
        PrimitiveTypeCode.Char => "char",
        PrimitiveTypeCode.SByte => "int8",
        PrimitiveTypeCode.Byte => "uint8",
        PrimitiveTypeCode.Int16 => "int16",
        PrimitiveTypeCode.UInt16 => "uint16",
        PrimitiveTypeCode.Int32 => "int32",
        PrimitiveTypeCode.UInt32 => "uint32",
        PrimitiveTypeCode.Int64 => "int64",
        PrimitiveTypeCode.UInt64 => "uint64",
        PrimitiveTypeCode.Single => "float32",
        PrimitiveTypeCode.Double => "float64",
        PrimitiveTypeCode.IntPtr => "native int",
        PrimitiveTypeCode.UIntPtr => "native uint",
        PrimitiveTypeCode.Object => "object",
        PrimitiveTypeCode.String => "string",
        PrimitiveTypeCode.TypedReference => "typedref",
        _ => throw new BadImageFormatException("Invalid primitive in metadata type."),
    };
}
