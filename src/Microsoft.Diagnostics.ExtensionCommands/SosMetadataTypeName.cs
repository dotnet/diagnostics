// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class SosMetadataTypeName(bool ilDasm) : ISignatureTypeProvider<string, int>
    {
        private static readonly SosMetadataTypeName s_eh = new(ilDasm: false);
        internal static readonly SosMetadataTypeName IlDasm = new(ilDasm: true);
        private const int MaxNesting = 64;

        internal static string Read(ISOSDacInterface dac, IMemoryService memory, ClrDataAddress module, uint token)
        {
            try
            {
                using MetadataReaderProvider metadata = DacCommandHelpers.OpenMetadata(dac, memory, module);
                if (metadata != null)
                {
                    return s_eh.Read(metadata.GetMetadataReader(), MetadataTokens.EntityHandle(unchecked((int)token)));
                }
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException)
            {
                Trace.TraceInformation($"Unable to resolve EH catch type token 0x{token:X8}: {ex.Message}");
                return $" [ERROR: INVALID TOKEN 0x{token:X8}] ";
            }
            return $"token_0x{token:X8}";
        }

        internal string Read(MetadataReader reader, EntityHandle handle, int depth = 0)
        {
            if (depth >= MaxNesting)
            {
                throw new BadImageFormatException("Metadata type is nested too deeply.");
            }
            if (handle.IsNil)
            {
                return "[*]";
            }
            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition:
                    TypeDefinition definition = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                    TypeDefinitionHandle owner = definition.GetDeclaringType();
                    return (ilDasm && owner.IsNil ? "[*]" : "") + Qualify(reader, definition.Namespace, definition.Name, owner, depth);
                case HandleKind.TypeReference:
                    TypeReference reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                    EntityHandle scope = reference.ResolutionScope;
                    string prefix = ilDasm && scope.IsNil ? "[*]" : "";
                    return prefix + Qualify(reader, reference.Namespace, reference.Name, ilDasm || scope.Kind == HandleKind.TypeReference ? scope : default, depth);
                case HandleKind.TypeSpecification:
                    return reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, depth + 1);
                default:
                    throw new BadImageFormatException("Metadata token does not describe a type.");
            }
        }

        private string Qualify(MetadataReader reader, StringHandle ns, StringHandle name, EntityHandle owner, int depth)
        {
            string typeName = reader.GetString(name);
            if (!ns.IsNil)
            {
                typeName = $"{reader.GetString(ns)}.{typeName}";
            }
            if (owner.IsNil)
            {
                return typeName;
            }
            if (ilDasm && owner.Kind == HandleKind.AssemblyReference)
            {
                return $"[{reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)owner).Name)}]{typeName}";
            }
            if (ilDasm && owner.Kind == HandleKind.ModuleReference)
            {
                return $"[.module {reader.GetString(reader.GetModuleReference((ModuleReferenceHandle)owner).Name)}]{typeName}";
            }
            return owner.Kind is HandleKind.TypeReference or HandleKind.TypeDefinition
                ? $"{Read(reader, owner, depth + 1)}{(ilDasm ? '/' : '+')}{typeName}"
                : typeName;
        }

        private string TypeKeyword(byte rawTypeKind) => ilDasm ? (SignatureTypeKind)rawTypeKind switch
        {
            SignatureTypeKind.Class => "class ",
            SignatureTypeKind.ValueType => "valuetype ",
            _ => "",
        } : "";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => TypeKeyword(rawTypeKind) + Read(reader, handle);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => TypeKeyword(rawTypeKind) + Read(reader, handle);
        public string GetTypeFromSpecification(MetadataReader reader, int depth, TypeSpecificationHandle handle, byte rawTypeKind) => Read(reader, handle, depth);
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
}
