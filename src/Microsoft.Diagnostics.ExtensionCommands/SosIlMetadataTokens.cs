// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class SosIlMetadataTokens(MetadataReader reader)
    {
        internal string Resolve(uint token)
        {
            try
            {
                int row = (int)(token & 0x00ffffff);
                switch (token >> 24)
                {
                    case 0x01:
                        return GetTypeReferenceName(MetadataTokens.TypeReferenceHandle(row));
                    case 0x02:
                        return GetTypeDefinitionName(MetadataTokens.TypeDefinitionHandle(row));
                    case 0x04:
                        FieldDefinition field = reader.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle(row));
                        return $"{GetTypeDefinitionName(field.GetDeclaringType())}::{Limit(reader.GetString(field.Name))}";
                    case 0x06:
                        MethodDefinition method = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row));
                        return FormatMethod(GetTypeDefinitionName(method.GetDeclaringType()), Limit(reader.GetString(method.Name)),
                            method.DecodeSignature(SosMetadataTypeName.IlDasm, 0));
                    case 0x0a:
                        MemberReference member = reader.GetMemberReference(MetadataTokens.MemberReferenceHandle(row));
                        string name = Limit(reader.GetString(member.Name));
                        string parent = member.Parent.Kind switch
                        {
                            HandleKind.TypeDefinition => GetTypeDefinitionName((TypeDefinitionHandle)member.Parent),
                            HandleKind.TypeReference => GetTypeReferenceName((TypeReferenceHandle)member.Parent),
                            HandleKind.TypeSpecification => Limit(SosMetadataTypeName.IlDasm.Read(reader, member.Parent)),
                            _ => "<unknown type token>",
                        };
                        return member.GetKind() == MemberReferenceKind.Method
                            ? FormatMethod(parent, name, member.DecodeMethodSignature(SosMetadataTypeName.IlDasm, 0))
                            : $"{parent}::{name}";
                    case 0x70:
                        string value = reader.GetUserString(MetadataTokens.UserStringHandle(row));
                        return $"\"{Sanitize(value)}\"";
                    default:
                        return $"<unknown token type {token & 0xff000000:x8}>";
                }
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException)
            {
                Trace.TraceInformation($"Unable to resolve IL token 0x{token:x8}: {ex.Message}");
                return (token >> 24) == 0x70 ? $"STRING {token:x}" : null;
            }
        }

        private string GetTypeDefinitionName(TypeDefinitionHandle handle)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            return Limit(GetQualifiedName(type.Namespace, type.Name));
        }

        private string GetTypeReferenceName(TypeReferenceHandle handle)
        {
            TypeReference type = reader.GetTypeReference(handle);
            return Limit(GetQualifiedName(type.Namespace, type.Name));
        }

        private string GetQualifiedName(StringHandle ns, StringHandle name) =>
            ns.IsNil ? reader.GetString(name) : $"{reader.GetString(ns)}.{reader.GetString(name)}";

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
