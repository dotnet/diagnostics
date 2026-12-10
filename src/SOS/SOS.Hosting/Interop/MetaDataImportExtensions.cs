// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace SOS.Hosting.Interop;

public static unsafe class MetaDataImportExtensions
{
    private const int StackNameCapacity = 512;

    private delegate int MetaDataStringGetter(char* buffer, uint count, uint* needed);

    public static bool TryGetTypeDefProps(this IMetaDataImport metadata, uint typeDef, [NotNullWhen(true)] out string? name, out TypeAttributes attributes)
    {
        char* buffer = stackalloc char[StackNameCapacity];
        uint nameLen = 0;
        uint flags = 0;
        if (metadata.GetTypeDefProps(typeDef, buffer, StackNameCapacity, &nameLen, &flags, null) < 0)
        {
            name = null;
            attributes = default;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => metadata.GetTypeDefProps(typeDef, buf, count, needed, null, null));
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
        char* buffer = stackalloc char[StackNameCapacity];
        uint nameLen = 0;
        uint scope = 0;
        if (metadata.GetTypeRefProps(typeRef, &scope, buffer, StackNameCapacity, &nameLen) < 0)
        {
            name = null;
            resolutionScope = 0;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => metadata.GetTypeRefProps(typeRef, null, buf, count, needed));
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
        char* buffer = stackalloc char[StackNameCapacity];

        if (metadata.GetMethodProps(methodDef, &td, buffer, StackNameCapacity, &nameLen, &flags, &sigBlob, &sigBlobLen, null, null) < 0)
        {
            typeDef = 0;
            name = null;
            attributes = default;
            signature = null;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => metadata.GetMethodProps(methodDef, null, buf, count, needed, null, null, null, null, null));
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
        char* buffer = stackalloc char[StackNameCapacity];
        uint td = 0;
        uint nameLen = 0;
        uint flags = 0;
        if (metadata.GetFieldProps(fieldDef, &td, buffer, StackNameCapacity, &nameLen, &flags, null, null, null, null, null) < 0)
        {
            typeDef = 0;
            name = null;
            attributes = default;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => metadata.GetFieldProps(fieldDef, null, buf, count, needed, null, null, null, null, null, null));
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
        char* buffer = stackalloc char[StackNameCapacity];
        uint parentToken = 0;
        uint nameLen = 0;
        byte* sigBlob = null;
        uint sigBlobLen = 0;
        if (metadata.GetMemberRefProps(memberRef, &parentToken, buffer, StackNameCapacity, &nameLen, &sigBlob, &sigBlobLen) < 0)
        {
            parent = 0;
            name = null;
            signature = null;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => metadata.GetMemberRefProps(memberRef, null, buf, count, needed, null, null));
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
        char* buffer = stackalloc char[StackNameCapacity];
        uint length = 0;
        if (metadata.GetUserString(userStringToken, buffer, StackNameCapacity, &length) < 0)
        {
            value = null;
            return false;
        }

        if (length <= StackNameCapacity)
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
        char* buffer = stackalloc char[StackNameCapacity];
        uint nameLen = 0;
        if (metadata.GetModuleRefProps(moduleRef, buffer, StackNameCapacity, &nameLen) < 0)
        {
            name = null;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => metadata.GetModuleRefProps(moduleRef, buf, count, needed));
        return name is not null;
    }

    public static bool TryGetAssemblyRefProps(this IMetaDataAssemblyImport assemblyImport, uint assemblyRef, [NotNullWhen(true)] out string? name)
    {
        char* buffer = stackalloc char[StackNameCapacity];
        uint nameLen = 0;
        if (assemblyImport.GetAssemblyRefProps(assemblyRef, null, null, buffer, StackNameCapacity, &nameLen, null, null, null, null) < 0)
        {
            name = null;
            return false;
        }

        name = nameLen <= StackNameCapacity
            ? ReadNullTerminatedString(new ReadOnlySpan<char>(buffer, (int)nameLen))
            : ReadMetaDataStringRented(nameLen, (buf, count, needed) => assemblyImport.GetAssemblyRefProps(assemblyRef, null, null, buf, count, needed, null, null, null, null));
        return name is not null;
    }

    private static string? ReadMetaDataStringRented(uint needed, MetaDataStringGetter getter)
    {
        if (needed > int.MaxValue)
        {
            return null;
        }

        char[] rented = ArrayPool<char>.Shared.Rent((int)needed);
        try
        {
            fixed (char* ptr = rented)
            {
                int status = getter(ptr, (uint)rented.Length, &needed);
                return status >= 0 && needed != 0 && needed <= (uint)rented.Length
                    ? ReadNullTerminatedString(rented.AsSpan(0, (int)needed))
                    : null;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static string ReadNullTerminatedString(ReadOnlySpan<char> buffer)
    {
        int terminator = buffer.IndexOf('\0');
        return (terminator >= 0 ? buffer[..terminator] : buffer).ToString();
    }
}
