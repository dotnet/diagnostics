// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;
using static SOS.Hosting.Interop.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    [Command(Name = "dumpil", Help = "Displays the Microsoft intermediate language (MSIL) that is associated with a managed method.")]
    public sealed class DumpIlCommand(IServiceProvider services, RuntimeWrapper runtime, IMemoryService memory, IHost host, IModuleService modules, ITarget target)
        : SosDacCommandBase(services, runtime)
    {
        private const int MaxBodySize = 64 * 1024 * 1024;
        private const string NoBody = "This method has no IL body (e.g. IL stubs generated for P/Invoke or Reverse P/Invoke marshaling).";

        [Argument<string>(Name = "address", Help = "A MethodDesc, DynamicMethod object, or raw IL body address.")]
        public string Address { get; set; }

        [Option<bool>(Name = "--il-pointer", Aliases = new[] { "-i", "/i" }, Help = "Interpret the address as a raw IL body pointer.")]
        public bool IlPointer { get; set; }

        [Option<bool>(Name = "--dml", Aliases = new[] { "/d" }, Help = "Enable debugger markup links.")]
        public bool DmlEnabled { get; set; }

        public override unsafe void Invoke()
        {
            if (WarnIfMinidumpSafeMode())
            {
                return;
            }
            if (!TryParseAddressOrExpression(Address, out ulong address) || address == 0)
            {
                throw new DiagnosticsException("Must pass a valid expression");
            }
            if (IlPointer)
            {
                DecodeMethodBody(AsTargetAddress(address), null);
                return;
            }

            ulong dacAddress = AsDacAddress(address);
            DacpMethodDescData method = default;
            if (TryReadObject(address, out DacpObjectData obj))
            {
                DecodeDynamicBody(address, obj);
            }
            else if (Dac.GetMethodDescData(dacAddress, 0, &method, 0, null, null) != 0)
            {
                throw new DiagnosticsException($"{FormatAddress(address)} is not a MethodDesc");
            }
            else if (method.bIsDynamic != 0 && method.managedDynamicMethodObject != 0)
            {
                ulong dynamicObject = AsTargetAddress(method.managedDynamicMethodObject);
                if (!TryReadObject(dynamicObject, out obj))
                {
                    WriteDynamicError(dynamicObject);
                    return;
                }
                DecodeDynamicBody(dynamicObject, obj);
            }
            else if ((method.MDToken & 0x00ffffff) == 0)
            {
                WriteLine(NoBody);
            }
            else
            {
                DecodeModuleBody(method);
            }
        }

        private unsafe void DecodeModuleBody(DacpMethodDescData method)
        {
            ulong body = 0;
            DacpProfilerILData profilerIl = default;
            if (Dac is ISOSDacInterface7 profiler &&
                profiler.GetProfilerModifiedILInformation(method.MethodDescPtr, &profilerIl) >= 0 &&
                profilerIl.type == DacpProfilerILData.ModificationType.ILModified)
            {
                WriteLine("Found profiler modified IL");
                body = profilerIl.il;
            }

            using MetadataReaderProvider provider = OpenMetadata(Dac, memory, method.ModulePtr);
            if (provider is null)
            {
                WriteLine("bad import");
                throw new DiagnosticsException($"Unable to retrieve IL for this method (ilAddr is {FormatAddress(0)}).");
            }
            MetadataReader metadata;
            try
            {
                metadata = provider.GetMetadataReader();
                if (body == 0)
                {
                    MethodDefinitionHandle handle = MetadataTokens.MethodDefinitionHandle((int)(method.MDToken & 0x00ffffff));
                    int rva = metadata.GetMethodDefinition(handle).RelativeVirtualAddress;
                    ClrDataAddress ilAddress = 0;
                    if (rva == 0 || Dac.GetILForModule(method.ModulePtr, rva, &ilAddress) != 0 || ilAddress == 0)
                    {
                        throw new DiagnosticsException($"Unable to retrieve IL for this method (ilAddr is {FormatAddress(0)}).");
                    }
                    body = ilAddress;
                }
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException)
            {
                throw new DiagnosticsException($"Unable to read metadata for the method's IL: {ex.Message}");
            }

            DecodeMethodBody(AsTargetAddress(body), new SosIlMetadataTokens(metadata).Resolve);
        }

        private void DecodeMethodBody(ulong address, Func<uint, string> resolveToken)
        {
            Span<byte> headerBytes = stackalloc byte[12];
            ReadMemory(address, headerBytes[..1]);
            bool fat = (headerBytes[0] & 3) == 3;
            if (fat)
            {
                ReadMemory(address, headerBytes);
            }
            SosIlDecoder.Header header = SosIlDecoder.Header.Read(fat ? headerBytes : headerBytes[..1]);
            int bodySize = header.CodeSize;
            if (bodySize > MaxBodySize - header.Size)
            {
                throw new DiagnosticsException("IL method body exceeds the supported size.");
            }
            ulong codeAddress = AddOffset(address, header.Size);
            byte[] code = new byte[bodySize];
            ReadMemory(codeAddress, code);

            List<SosIlDecoder.ExceptionRegion> regions = new();
            if (header.HasSections)
            {
                ulong endOfCode = AddOffset(codeAddress, bodySize);
                ulong sectionAddress = AddOffset(endOfCode, (int)((4 - (endOfCode & 3)) & 3));
                Span<byte> sectionHeader = stackalloc byte[4];
                SosIlDecoder.Section section;
                do
                {
                    Console.CancellationToken.ThrowIfCancellationRequested();
                    ReadMemory(sectionAddress, sectionHeader);
                    section = SosIlDecoder.Section.Read(sectionHeader);
                    if (sectionAddress - address + (uint)section.Size > MaxBodySize)
                    {
                        throw new DiagnosticsException("IL method sections exceed the supported size.");
                    }
                    if (section.IsExceptionTable)
                    {
                        byte[] bytes = new byte[section.Size];
                        ReadMemory(sectionAddress, bytes);
                        section.ReadRegions(bytes, code.Length, regions);
                    }
                    sectionAddress = AddOffset(sectionAddress, (section.Size + 3) & ~3);
                }
                while (section.HasMoreSections);
            }

            WriteLine($"ilAddr = {FormatAddress(address)}");
            SosIlDecoder.Decode(code, resolveToken, regions, WriteLine, Console.CancellationToken);
        }

        private void DecodeDynamicBody(ulong address, DacpObjectData obj)
        {
            bool dml = UseDml(host.HostType, DmlEnabled);
            DacObjectRenderer fields = new(Dac, Console, memory, modules, target.OperatingSystem, dml);
            if ((!TryReadField(fields, address, obj, "m_resolver", out ulong resolver) &&
                 !TryReadField(fields, address, obj, "_resolver", out resolver)) ||
                !TryReadObject(resolver, out DacpObjectData resolverObject) ||
                !TryReadField(fields, resolver, resolverObject, "m_code", out ulong codeArray) ||
                !TryReadObject(codeArray, out DacpObjectData code) ||
                code.ObjectType != DacpObjectType.OBJ_ARRAY || code.dwComponentSize != 1 ||
                !TryReadField(fields, resolver, resolverObject, "m_scope", out ulong scope) ||
                !TryReadObject(scope, out DacpObjectData scopeObject) ||
                !TryReadField(fields, scope, scopeObject, "m_tokens", out ulong tokens) ||
                !TryReadObject(tokens, out DacpObjectData tokenList) ||
                !TryReadField(fields, tokens, tokenList, "_items", out ulong items) ||
                !TryReadObject(items, out DacpObjectData tokenArray) ||
                tokenArray.ObjectType != DacpObjectType.OBJ_ARRAY || tokenArray.dwComponentSize != (uint)memory.PointerSize)
            {
                WriteDynamicError(address);
                return;
            }
            if (code.dwNumComponents > MaxBodySize)
            {
                throw new DiagnosticsException("Dynamic IL exceeds the supported size.");
            }

            byte[] bytes = new byte[(int)code.dwNumComponents];
            ReadMemory(AsTargetAddress(code.ArrayDataPtr), bytes);
            string prefix = host.HostType == HostType.DbgEng ? "!" : "";
            WriteLine("This is dynamic IL. Exception info is not reported at this time.");
            WriteLine($"If a token is unresolved, run \"{prefix}dumpobj <addr>\" on the addr given");
            WriteLine("in parenthesis. You can also look at the token table yourself, by");
            WriteLine($"running \"{prefix}dumparray {FormatAddress(items)}\".");
            WriteLine();
            SosIlDecoder.Decode(bytes, token => ResolveDynamicToken(fields, tokenArray, token), [], WriteLine, Console.CancellationToken);
        }

        private unsafe string ResolveDynamicToken(DacObjectRenderer fields, DacpObjectData tokens, uint token)
        {
            uint row = token & 0x00ffffff;
            ulong entry = 0;
            if (row < tokens.dwNumComponents)
            {
                memory.ReadPointer(AddOffset(AsTargetAddress(tokens.ArrayDataPtr), (long)row * memory.PointerSize), out entry);
            }
            string unresolved = $"{token:x} ({FormatAddress(entry)})";
            switch (token >> 24)
            {
                case 0x01:
                case 0x04:
                case 0x0a:
                case 0x11:
                    return unresolved;
                case 0x02:
                    if (entry != 0 && memory.ReadPointer(AddOffset(entry, memory.PointerSize), out ulong type) &&
                        TryReadObject(type, out DacpObjectData typeObject) &&
                        TryReadField(fields, type, typeObject, "m_handle", out ulong table) &&
                        GetMethodTableName(Dac, AsDacAddress(table)) is string typeName)
                    {
                        return $"{token:x} \"{typeName}\"";
                    }
                    return "<invalid MethodTable>";
                case 0x06:
                    if (TryReadObject(entry, out DacpObjectData handleObject) &&
                        TryReadField(fields, entry, handleObject, "m_value", out ulong methodInfo) &&
                        TryReadObject(methodInfo, out DacpObjectData methodObject) &&
                        TryReadField(fields, methodInfo, methodObject, "m_handle", out ulong methodDesc))
                    {
                        Span<char> name = stackalloc char[2048];
                        fixed (char* buffer = name)
                        {
                            if (Dac.GetMethodDescName(AsDacAddress(methodDesc), (uint)name.Length, buffer, null) == 0)
                            {
                                return $"{token:x} {ReadNullTerminatedString(name)}";
                            }
                        }
                    }
                    return unresolved;
                case 0x70:
                    return $"{token:x} \"{ReadDynamicString(entry)}\"";
                default:
                    return $"<unknown token type (token={token:x8})>";
            }
        }

        private unsafe string ReadDynamicString(ulong address)
        {
            const uint maxStringSize = 0x200000;
            if (!TryReadObject(address, out DacpObjectData data) || data.ObjectType != DacpObjectType.OBJ_STRING)
            {
                return "<Invalid Object>";
            }
            if (!memory.ReadDword(AddOffset(address, memory.PointerSize), out uint length))
            {
                return "Error getting string data";
            }
            if (data.Size > maxStringSize || length > maxStringSize)
            {
                return "<String is invalid or too large to print>";
            }
            char[] chars = new char[length + 1];
            fixed (char* buffer = chars)
            {
                return Dac.GetObjectStringData(AsDacAddress(address), length + 1, buffer, null) == 0 ? ReadNullTerminatedString(chars) : "<Invalid Object>";
            }
        }

        private static bool TryReadField(DacObjectRenderer fields, ulong address, DacpObjectData data, string field, out ulong value) =>
            fields.TryReadInstancePointer(address, data.MethodTable, field, out value, searchParents: true) && value != 0;

        private unsafe bool TryReadObject(ulong address, out DacpObjectData obj)
        {
            DacpObjectData data = default;
            bool success = address != 0 && Dac.GetObjectData(AsDacAddress(address), &data) == 0;
            obj = data;
            return success;
        }

        private void WriteDynamicError(ulong address)
        {
            Write("Error gathering dynamic info from object at ");
            WriteDacAddressLink(Console, AsDacAddress(address), memory.PointerSize, "DumpObj", UseDml(host.HostType, DmlEnabled), DmlEnabled);
            WriteLine(".");
        }

        private void ReadMemory(ulong address, Span<byte> bytes)
        {
            if (!bytes.IsEmpty && (!memory.ReadMemory(address, bytes, out int read) || read != bytes.Length))
            {
                throw new DiagnosticsException($"Failed to read IL memory at {FormatAddress(address)}.");
            }
        }

        private static ulong AddOffset(ulong address, long offset) =>
            (ulong)offset <= ulong.MaxValue - address ? address + (ulong)offset : throw new DiagnosticsException("IL address overflow.");

        private ulong AsDacAddress(ulong address) => ToClrDataAddress(address, memory.PointerSize);
        private ulong AsTargetAddress(ulong address) => ToTargetAddress(address, memory.PointerSize);
        private string FormatAddress(ulong address) => FormatDacAddress(address, memory.PointerSize, upperCase: target.OperatingSystem == OSPlatform.Windows);
    }
}
