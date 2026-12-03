// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Diagnostics.DataContractReader.Contracts;
using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace SOS.Hosting.Interop
{
    public static unsafe class MetaDataImportExtensions
    {
        private const int DefaultNameCapacity = 2048;

        public static string GetTypeDefName(this IMetaDataImport metadata, uint typeDef, bool includeEnclosing = true)
        {
            Span<char> buffer = stackalloc char[DefaultNameCapacity];
            uint nameLen = 0;
            uint flags = 0;
            fixed (char* ptr = buffer)
            {
                if (metadata.GetTypeDefProps(typeDef, ptr, (uint)buffer.Length, &nameLen, &flags, null) < 0)
                {
                    return null;
                }
            }

            string name = ReadNullTerminatedString(buffer[..(int)Math.Min(nameLen, (uint)buffer.Length)]);
            if (includeEnclosing && ((TypeAttributes)flags & TypeAttributes.VisibilityMask) >= TypeAttributes.NestedPublic)
            {
                uint enclosing = 0;
                if (metadata.GetNestedClassProps(typeDef, &enclosing) >= 0 && enclosing != 0 && enclosing != typeDef)
                {
                    string parent = metadata.GetTypeDefName(enclosing, includeEnclosing: true);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        return $"{parent}+{name}";
                    }
                }
            }
            return name;
        }

        public static string GetTypeRefName(this IMetaDataImport metadata, uint typeRef)
        {
            Span<char> buffer = stackalloc char[DefaultNameCapacity];
            uint nameLen = 0;
            fixed (char* ptr = buffer)
            {
                if (metadata.GetTypeRefProps(typeRef, null, ptr, (uint)buffer.Length, &nameLen) < 0)
                {
                    return null;
                }
            }

            return ReadNullTerminatedString(buffer[..(int)Math.Min(nameLen, (uint)buffer.Length)]);
        }

        public static string ResolveTypeToken(this IMetaDataImport metadata, uint token) => (token >> 24) switch
        {
            0x02 => metadata.GetTypeDefName(token, includeEnclosing: false),
            0x01 => metadata.GetTypeRefName(token),
            _ => null,
        };

        public static bool TryGetMethodProps(
            this IMetaDataImport metadata,
            uint methodDef,
            out uint typeDef,
            out string name,
            out MethodAttributes attributes,
            out byte[] signature)
        {
            uint td = 0;
            uint nameLen = 0;
            uint flags = 0;
            byte* sigBlob = null;
            uint sigBlobLen = 0;
            Span<char> buffer = stackalloc char[1024];

            int hr;
            fixed (char* ptr = buffer)
            {
                hr = metadata.GetMethodProps(methodDef, &td, ptr, (uint)buffer.Length, &nameLen, &flags, &sigBlob, &sigBlobLen, null, null);
            }

            if (hr < 0)
            {
                typeDef = 0;
                name = null;
                attributes = default;
                signature = null;
                return false;
            }

            typeDef = td;
            name = ReadNullTerminatedString(buffer[..(int)Math.Min(nameLen, (uint)buffer.Length)]);
            attributes = (MethodAttributes)flags;
            signature = sigBlob is not null && sigBlobLen > 0 ? new ReadOnlySpan<byte>(sigBlob, (int)sigBlobLen).ToArray() : null;
            return true;
        }

        public static bool TryGetMethodAttributes(this IMetaDataImport metadata, uint methodDef, out MethodAttributes attributes)
        {
            uint flags = 0;
            if (metadata.GetMethodProps(methodDef, null, null, 0, null, &flags, null, null, null, null) < 0)
            {
                attributes = default;
                return false;
            }
            attributes = (MethodAttributes)flags;
            return true;
        }

        public static string GetParameterName(this IMetaDataImport metadata, uint methodDef, MethodAttributes methodAttributes, uint index)
        {
            bool isStatic = (methodAttributes & MethodAttributes.Static) != 0;
            if (index == 0 && !isStatic)
            {
                return "this";
            }

            uint seq = isStatic ? index + 1 : index;
            uint paramDef = 0;
            if (metadata.GetParamForMethodIndex(methodDef, seq, &paramDef) >= 0)
            {
                Span<char> buffer = stackalloc char[DefaultNameCapacity];
                uint nameLen = 0;
                fixed (char* ptr = buffer)
                {
                    if (metadata.GetParamProps(paramDef, null, null, ptr, (uint)buffer.Length, &nameLen, null, null, null, null) >= 0 && nameLen > 0)
                    {
                        string name = ReadNullTerminatedString(buffer[..(int)Math.Min(nameLen, (uint)buffer.Length)]);
                        if (name.Length > 0)
                        {
                            return name;
                        }
                    }
                }
            }

            return $"param_{index}";
        }

        public static List<uint> EnumFields(this IMetaDataImport metadata, uint typeDef)
        {
            List<uint> fields = [];
            nint fieldEnum = 0;
            uint fieldDef = 0;
            uint count = 0;
            try
            {
                while (metadata.EnumFields(&fieldEnum, typeDef, &fieldDef, 1, &count) >= 0 && count != 0)
                {
                    fields.Add(fieldDef);
                }
            }
            finally
            {
                if (fieldEnum != 0)
                {
                    metadata.CloseEnum(fieldEnum);
                }
            }
            return fields;
        }

        public static bool TryGetFieldProps(this IMetaDataImport metadata, uint fieldDef, out string name, out FieldAttributes attributes)
        {
            Span<char> buffer = stackalloc char[DefaultNameCapacity];
            uint nameLen = 0;
            uint flags = 0;
            fixed (char* ptr = buffer)
            {
                if (metadata.GetFieldProps(fieldDef, null, ptr, (uint)buffer.Length, &nameLen, &flags, null, null, null, null, null) < 0)
                {
                    name = null;
                    attributes = default;
                    return false;
                }
            }

            name = ReadNullTerminatedString(buffer[..(int)Math.Min(nameLen, (uint)buffer.Length)]);
            attributes = (FieldAttributes)flags;
            return true;
        }

        public static bool TryGetEnumUnderlyingType(this IMetaDataImport metadata, uint typeDef, out CorElementType underlyingType)
        {
            underlyingType = CorElementType.End;
            foreach (uint fieldDef in metadata.EnumFields(typeDef))
            {
                uint fieldAttr = 0;
                byte* sigBlob = null;
                uint sigBlobLength = 0;
                if (metadata.GetFieldProps(fieldDef, null, null, 0, null, &fieldAttr, &sigBlob, &sigBlobLength, null, null, null) >= 0 &&
                    ((FieldAttributes)fieldAttr & FieldAttributes.Static) == 0 && sigBlob is not null && sigBlobLength >= 2)
                {
                    underlyingType = (CorElementType)sigBlob[1];
                    return true;
                }
            }
            return false;
        }

        public static bool TryGetEnumFieldConstant(this IMetaDataImport metadata, uint fieldDef, CorElementType underlyingType, out string name, out ulong value)
        {
            const FieldAttributes RequiredAttributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault;

            Span<char> buffer = stackalloc char[DefaultNameCapacity];
            uint nameLen = 0;
            uint fieldAttr = 0;
            void* rawValue = null;
            uint rawValueLen = 0;
            fixed (char* ptr = buffer)
            {
                if (metadata.GetFieldProps(fieldDef, null, ptr, (uint)buffer.Length, &nameLen, &fieldAttr, null, null, null, &rawValue, &rawValueLen) < 0)
                {
                    name = null;
                    value = 0;
                    return false;
                }
            }

            if (((FieldAttributes)fieldAttr & RequiredAttributes) != RequiredAttributes || rawValue is null)
            {
                name = null;
                value = 0;
                return false;
            }

            name = ReadNullTerminatedString(buffer[..(int)Math.Min(nameLen, (uint)buffer.Length)]);
            value = underlyingType switch
            {
                CorElementType.Char or CorElementType.I1 => unchecked((ulong)(*(sbyte*)rawValue)),
                CorElementType.U1 => *(byte*)rawValue,
                CorElementType.I2 => unchecked((ulong)(*(short*)rawValue)),
                CorElementType.U2 => *(ushort*)rawValue,
                CorElementType.I4 or CorElementType.I => unchecked((ulong)(*(int*)rawValue)),
                CorElementType.U4 => *(uint*)rawValue,
                CorElementType.I8 => unchecked((ulong)(*(long*)rawValue)),
                CorElementType.U8 => *(ulong*)rawValue,
                _ => 0,
            };
            return true;
        }

        private static string ReadNullTerminatedString(ReadOnlySpan<char> buffer)
        {
            int terminator = buffer.IndexOf('\0');
            return (terminator >= 0 ? buffer[..terminator] : buffer).ToString();
        }
    }
}
