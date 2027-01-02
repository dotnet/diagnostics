// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.Diagnostics.DataContractReader.Contracts;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using static Microsoft.Diagnostics.DebugServices.Interop.ComStringHelpers;

namespace Microsoft.Diagnostics.DebugServices.Interop.ClrData;

public static unsafe class MetaDataImportExtensions
{
    public static bool TryGetTypeDefProps(this IMetaDataImport metadata, uint typeDef, [NotNullWhen(true)] out string? name, out TypeAttributes attributes)
    {
        char* buffer = stackalloc char[StackStringCapacity];
        uint nameLen = 0;
        uint flags = 0;
        if (metadata.GetTypeDefProps(typeDef, buffer, StackStringCapacity, &nameLen, &flags, null) < 0)
        {
            name = null;
            attributes = default;
            return false;
        }

        name = nameLen <= StackStringCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadComStringRented(nameLen, (count, buf, needed) => metadata.GetTypeDefProps(typeDef, buf, count, needed, null, null));
        if (name is null)
        {
            attributes = default;
            return false;
        }

        attributes = (TypeAttributes)flags;
        return true;
    }

    public static bool TryGetTypeRefProps(this IMetaDataImport metadata, uint typeRef, [NotNullWhen(true)] out string? name, out uint resolutionScope)
    {
        char* buffer = stackalloc char[StackStringCapacity];
        uint nameLen = 0;
        uint scope = 0;
        if (metadata.GetTypeRefProps(typeRef, &scope, buffer, StackStringCapacity, &nameLen) < 0)
        {
            name = null;
            resolutionScope = 0;
            return false;
        }

        name = nameLen <= StackStringCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadComStringRented(nameLen, (count, buf, needed) => metadata.GetTypeRefProps(typeRef, null, buf, count, needed));
        if (name is null)
        {
            resolutionScope = 0;
            return false;
        }

        resolutionScope = scope;
        return true;
    }

    public static bool TryGetNestedClassProps(this IMetaDataImport metadata, uint typeDef, out uint enclosingType)
    {
        uint enclosing = 0;
        if (metadata.GetNestedClassProps(typeDef, &enclosing) < 0 || enclosing == 0)
        {
            enclosingType = 0;
            return false;
        }

        enclosingType = enclosing;
        return true;
    }

    public static string? GetTypeDefName(this IMetaDataImport metadata, uint typeDef, bool includeEnclosing = true)
    {
        if (!metadata.TryGetTypeDefProps(typeDef, out string? name, out TypeAttributes attributes))
        {
            return null;
        }

        if (includeEnclosing && (attributes & TypeAttributes.VisibilityMask) >= TypeAttributes.NestedPublic &&
            metadata.TryGetNestedClassProps(typeDef, out uint enclosing) && enclosing != typeDef)
        {
            string? parent = metadata.GetTypeDefName(enclosing, includeEnclosing: true);
            if (!string.IsNullOrEmpty(parent))
            {
                return $"{parent}+{name}";
            }
        }
        return name;
    }

    public static bool TryGetMethodProps(
        this IMetaDataImport metadata,
        uint methodDef,
        out uint typeDef,
        [NotNullWhen(true)] out string? name,
        out MethodAttributes attributes,
        out byte[]? signature)
    {
        uint td = 0;
        uint nameLen = 0;
        uint flags = 0;
        byte* sigBlob = null;
        uint sigBlobLen = 0;
        char* buffer = stackalloc char[StackStringCapacity];

        if (metadata.GetMethodProps(methodDef, &td, buffer, StackStringCapacity, &nameLen, &flags, &sigBlob, &sigBlobLen, null, null) < 0)
        {
            typeDef = 0;
            name = null;
            attributes = default;
            signature = null;
            return false;
        }

        name = nameLen <= StackStringCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadComStringRented(nameLen, (count, buf, needed) => metadata.GetMethodProps(methodDef, null, buf, count, needed, null, null, null, null, null));
        if (name is null)
        {
            typeDef = 0;
            attributes = default;
            signature = null;
            return false;
        }

        typeDef = td;
        attributes = (MethodAttributes)flags;
        signature = sigBlob is not null && sigBlobLen > 0 ? new ReadOnlySpan<byte>(sigBlob, (int)sigBlobLen).ToArray() : null;
        return true;
    }

    public static bool TryGetFieldProps(this IMetaDataImport metadata, uint fieldDef, [NotNullWhen(true)] out string? name, out FieldAttributes attributes) =>
        metadata.TryGetFieldProps(fieldDef, out _, out name, out attributes);

    public static bool TryGetFieldProps(this IMetaDataImport metadata, uint fieldDef, out uint typeDef, [NotNullWhen(true)] out string? name, out FieldAttributes attributes)
    {
        char* buffer = stackalloc char[StackStringCapacity];
        uint td = 0;
        uint nameLen = 0;
        uint flags = 0;
        if (metadata.GetFieldProps(fieldDef, &td, buffer, StackStringCapacity, &nameLen, &flags, null, null, null, null, null) < 0)
        {
            typeDef = 0;
            name = null;
            attributes = default;
            return false;
        }

        name = nameLen <= StackStringCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadComStringRented(nameLen, (count, buf, needed) => metadata.GetFieldProps(fieldDef, null, buf, count, needed, null, null, null, null, null, null));
        if (name is null)
        {
            typeDef = 0;
            attributes = default;
            return false;
        }

        typeDef = td;
        attributes = (FieldAttributes)flags;
        return true;
    }

    public static bool TryGetMemberRefProps(
        this IMetaDataImport metadata,
        uint memberRef,
        out uint parent,
        [NotNullWhen(true)] out string? name,
        out byte[]? signature)
    {
        char* buffer = stackalloc char[StackStringCapacity];
        uint parentToken = 0;
        uint nameLen = 0;
        byte* sigBlob = null;
        uint sigBlobLen = 0;
        if (metadata.GetMemberRefProps(memberRef, &parentToken, buffer, StackStringCapacity, &nameLen, &sigBlob, &sigBlobLen) < 0)
        {
            parent = 0;
            name = null;
            signature = null;
            return false;
        }

        name = nameLen <= StackStringCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadComStringRented(nameLen, (count, buf, needed) => metadata.GetMemberRefProps(memberRef, null, buf, count, needed, null, null));
        if (name is null)
        {
            parent = 0;
            signature = null;
            return false;
        }

        parent = parentToken;
        signature = sigBlob is not null && sigBlobLen > 0 ? new ReadOnlySpan<byte>(sigBlob, (int)sigBlobLen).ToArray() : null;
        return true;
    }

    public static bool TryGetUserString(this IMetaDataImport metadata, uint userStringToken, [NotNullWhen(true)] out string? value)
    {
        char* buffer = stackalloc char[StackStringCapacity];
        uint length = 0;
        if (metadata.GetUserString(userStringToken, buffer, StackStringCapacity, &length) < 0)
        {
            value = null;
            return false;
        }

        if (length <= StackStringCapacity)
        {
            value = new string(buffer, 0, (int)length);
            return true;
        }

        if (length > int.MaxValue)
        {
            value = null;
            return false;
        }

        char[] rented = ArrayPool<char>.Shared.Rent((int)length);
        try
        {
            fixed (char* ptr = rented)
            {
                int status = metadata.GetUserString(userStringToken, ptr, (uint)rented.Length, &length);
                if (status < 0 || length > (uint)rented.Length)
                {
                    value = null;
                    return false;
                }
                value = new string(ptr, 0, (int)length);
                return true;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    public static bool TryGetModuleRefProps(this IMetaDataImport metadata, uint moduleRef, [NotNullWhen(true)] out string? name)
    {
        name = ReadComString((count, buf, needed) => metadata.GetModuleRefProps(moduleRef, buf, count, needed));
        return name is not null;
    }

    public static bool TryGetAssemblyRefProps(this IMetaDataAssemblyImport assemblyImport, uint assemblyRef, [NotNullWhen(true)] out string? name)
    {
        name = ReadComString((count, buf, needed) => assemblyImport.GetAssemblyRefProps(assemblyRef, null, null, buf, count, needed, null, null, null, null));
        return name is not null;
    }

    public static string? GetTypeRefName(this IMetaDataImport metadata, uint typeRef)
        => metadata.TryGetTypeRefProps(typeRef, out string? name, out _) ? name : null;

    public static string? ResolveTypeToken(this IMetaDataImport metadata, uint token)
        => (HandleKind)(token >> 24) switch
        {
            HandleKind.TypeDefinition => metadata.GetTypeDefName(token),
            HandleKind.TypeReference => metadata.GetTypeRefName(token),
            _ => null,
        };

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
            uint resolvedParamDef = paramDef;
            string? name = ReadComString((count, buf, needed) => metadata.GetParamProps(resolvedParamDef, null, null, buf, count, needed, null, null, null, null));
            if (!string.IsNullOrEmpty(name))
            {
                return name;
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

    public static bool TryGetEnumFieldConstant(this IMetaDataImport metadata, uint fieldDef, CorElementType underlyingType, [NotNullWhen(true)] out string? name, out ulong value)
    {
        const FieldAttributes RequiredAttributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault;

        char* buffer = stackalloc char[StackStringCapacity];
        uint nameLen = 0;
        uint fieldAttr = 0;
        void* rawValue = null;
        uint rawValueLen = 0;
        if (metadata.GetFieldProps(fieldDef, null, buffer, StackStringCapacity, &nameLen, &fieldAttr, null, null, null, &rawValue, &rawValueLen) < 0)
        {
            name = null;
            value = 0;
            return false;
        }

        if (((FieldAttributes)fieldAttr & RequiredAttributes) != RequiredAttributes || rawValue is null)
        {
            name = null;
            value = 0;
            return false;
        }

        name = nameLen <= StackStringCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadComStringRented(nameLen, (count, buf, needed) => metadata.GetFieldProps(fieldDef, null, buf, count, needed, null, null, null, null, null, null));
        if (name is null)
        {
            value = 0;
            return false;
        }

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
}
