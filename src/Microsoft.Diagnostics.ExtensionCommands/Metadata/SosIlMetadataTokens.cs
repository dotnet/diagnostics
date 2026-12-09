// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable
using System;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using SOS.Hosting.Interop;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class SosIlMetadataTokens(IMetaDataImport metadata)
    {
        private readonly IlMetadataTypeName _typeName = new(metadata);

        internal string? Resolve(uint token)
        {
            HandleKind kind = (HandleKind)(token >> 24);
            try
            {
                switch (kind)
                {
                    case HandleKind.TypeReference:
                        return metadata.TryGetTypeRefProps(token, out string? typeRefName, out _) ? Limit(typeRefName) : null;
                    case HandleKind.TypeDefinition:
                        return metadata.TryGetTypeDefProps(token, out string? typeDefName, out _) ? Limit(typeDefName) : null;
                    case HandleKind.FieldDefinition:
                        return metadata.TryGetFieldProps(token, out uint fieldType, out string? fieldName, out _)
                            ? $"{GetTypeDefinitionName(fieldType)}::{Limit(fieldName)}"
                            : null;
                    case HandleKind.MethodDefinition:
                        if (!metadata.TryGetMethodProps(token, out uint methodType, out string? methodName, out _, out byte[]? methodSig) || methodSig is null)
                        {
                            return null;
                        }
                        return FormatMethod(GetTypeDefinitionName(methodType), Limit(methodName), DecodeMethodSignature(methodSig));
                    case HandleKind.MemberReference:
                        if (!metadata.TryGetMemberRefProps(token, out uint parentToken, out string? memberName, out byte[]? memberSig) || memberSig is null)
                        {
                            return null;
                        }
                        string name = Limit(memberName);
                        string parent = (HandleKind)(parentToken >> 24) switch
                        {
                            HandleKind.TypeDefinition => GetTypeDefinitionName(parentToken),
                            HandleKind.TypeReference => metadata.TryGetTypeRefProps(parentToken, out string? refName, out _) ? Limit(refName) : "<unknown type token>",
                            HandleKind.TypeSpecification => Limit(_typeName.Read(parentToken)),
                            _ => "<unknown type token>",
                        };
                        bool isField = memberSig.Length > 0 && (memberSig[0] & 0x0f) == (byte)SignatureKind.Field;
                        return isField ? $"{parent}::{name}" : FormatMethod(parent, name, DecodeMethodSignature(memberSig));
                    case HandleKind.UserString:
                        return metadata.TryGetUserString(token, out string? value)
                            ? $"\"{Sanitize(value)}\""
                            : $"STRING {token:x}";
                    default:
                        return $"<unknown token type {token & 0xff000000:x8}>";
                }
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException)
            {
                Trace.TraceInformation($"Unable to resolve IL token 0x{token:x8}: {ex.Message}");
                return kind == HandleKind.UserString ? $"STRING {token:x}" : null;
            }
        }

        private unsafe MethodSignature<string> DecodeMethodSignature(byte[] signature)
        {
            fixed (byte* ptr = signature)
            {
                BlobReader blob = new(ptr, signature.Length);
                return new SignatureDecoder<string, int>(_typeName, metadataReader: null!, 0).DecodeMethodSignature(ref blob);
            }
        }

        private string GetTypeDefinitionName(uint typeDef) =>
            (typeDef & 0x00ffffff) != 0 && metadata.TryGetTypeDefProps(typeDef, out string? name, out _) ? Limit(name) : "";

        private static string FormatMethod(string type, string name, MethodSignature<string> signature) =>
            $"{signature.ReturnType} {type}::{name}({string.Join(",", signature.ParameterTypes)})";

        private static string Limit(string name) => name.Length > 48 ? name[..48] : name;

        private static string Sanitize(string value)
        {
            const int limit = 79;
            int terminator = value.IndexOf('\0');
            int count = terminator >= 0 ? terminator : value.Length;
            int length = Math.Min(count, limit);
            char[] chars = new char[length];
            for (int i = 0; i < length; i++)
            {
                char ch = value[i];
                chars[i] = ch < ' ' || ch >= 0x80 ? '.' : ch;
            }
            return new string(chars) + (count >= limit ? "..." : "");
        }
    }
}
