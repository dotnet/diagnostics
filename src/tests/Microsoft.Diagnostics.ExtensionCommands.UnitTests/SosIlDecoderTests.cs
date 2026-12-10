// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests
{
    public sealed class SosIlDecoderTests
    {
        private static int s_sampleField;

        [Fact]
        public void FormatsModuleLocalTypesInMethodOperands()
        {
            MetadataBuilder metadata = new();
            metadata.AddModule(0, metadata.GetOrAddString("Example"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
            MethodDefinitionHandle method = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static,
                MethodImplAttributes.IL, metadata.GetOrAddString("Use"),
                metadata.GetOrAddBlob(new byte[] { 0x00, 0x01, 0x01, 0x12, 0x08 }), -1, MetadataTokens.ParameterHandle(1));
            metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"),
                default, MetadataTokens.FieldDefinitionHandle(1), method);
            metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString("Example"), metadata.GetOrAddString("Counter"),
                default, MetadataTokens.FieldDefinitionHandle(1), method);
            BlobBuilder image = new();
            new MetadataRootBuilder(metadata).Serialize(image, methodBodyStreamRva: 0, mappedFieldDataStreamRva: 0);

            using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(image.ToImmutableArray());
            using TestMetaDataImport import = new(provider.GetMetadataReader());
            SosIlMetadataTokens tokens = new(import);
            Assert.Equal("void Example.Counter::Use(class [*]Example.Counter)", tokens.Resolve((uint)MetadataTokens.GetToken(method)));
        }

        [Fact]
        public void DecodesTryCatchFinallyMethod()
        {
            string[] lines = DecodeMethod(nameof(TryCatchFinallySample));
            AssertContainsInOrder(
                lines,
                ".try",
                "{",
                "  .try",
                "  {",
                "    IL_",
                "  } // end .try",
                "  .catch",
                "  {",
                "    IL_",
                "  } // end .catch",
                "} // end .try",
                ".finally",
                "{",
                "::s_sampleField",
                "} // end .finally");
        }

        [Fact]
        public void DecodesSwitchAndConstantsMethod()
        {
            string[] lines = DecodeMethod(nameof(SwitchAndConstantsSample));
            AssertContainsInOrder(
                lines,
                "switch (IL_",
                "ldc.r4 1.500000",
                "ldc.r8 3.250000",
                "ldc.i8 4294967297",
                "ldc.i4 100000");
        }

        [Fact]
        public void DecodesMemberAndStringTokensMethod()
        {
            string[] lines = DecodeMethod(nameof(MemberAndStringSample));
            AssertContainsInOrder(
                lines,
                "ldstr \"item\"",
                "callvirt void class [System.Collections]System.Collections.Generic.List`1<string>::Add(!0)",
                "callvirt int32 class [System.Collections]System.Collections.Generic.List`1<string>::get_Count()",
                "stsfld Microsoft.Diagnostics.ExtensionCommands.UnitTests.SosIlDecoderTests::s_sampleField");
        }

        private static string[] DecodeMethod(string methodName) =>
            DecodeMethod(typeof(SosIlDecoderTests).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!);

        private static unsafe string[] DecodeMethod(MethodInfo method)
        {
            MethodBody body = method.GetMethodBody()!;
            byte[] code = body.GetILAsByteArray()!;
            List<SosIlDecoder.ExceptionRegion> regions = body.ExceptionHandlingClauses
                .Select(c => new SosIlDecoder.ExceptionRegion(
                    c.TryOffset,
                    c.TryOffset + c.TryLength,
                    c.HandlerOffset,
                    c.HandlerOffset + c.HandlerLength,
                    c.Flags == ExceptionHandlingClauseOptions.Finally))
                .ToList();

            Assert.True(method.Module.Assembly.TryGetRawMetadata(out byte* metadataBlob, out int metadataLength));
            using TestMetaDataImport import = new(new MetadataReader(metadataBlob, metadataLength));
            SosIlMetadataTokens tokens = new(import);
            List<string> lines = [];
            SosIlDecoder.Decode(code, tokens.Resolve, regions, lines.Add, TestContext.Current.CancellationToken);
            return lines.ToArray();
        }

        private static void AssertContainsInOrder(string[] lines, params string[] expected)
        {
            int index = 0;
            foreach (string pattern in expected)
            {
                int match = Array.FindIndex(lines, index, l => l.Contains(pattern, StringComparison.Ordinal));
                Assert.True(
                    match >= 0,
                    $"Expected line containing \"{pattern}\" at or after line {index}, but got:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
                index = match + 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int TryCatchFinallySample(int value)
        {
            int result = 0;
            try
            {
                try
                {
                    result = value + 1;
                }
                catch (InvalidOperationException)
                {
                    result = -1;
                }
            }
            finally
            {
                s_sampleField = result;
            }
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SwitchAndConstantsSample(int selector, ref float f, ref double d, ref long l, ref int i)
        {
            switch (selector)
            {
                case 0:
                    f = 1.5f;
                    break;
                case 1:
                    d = 3.25;
                    break;
                case 2:
                    l = 0x1_0000_0001L;
                    break;
                case 3:
                    i = 100000;
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MemberAndStringSample(List<string> items)
        {
            items.Add("item");
            s_sampleField = items.Count;
        }

        private sealed unsafe class TestMetaDataImport(MetadataReader reader) : IMetaDataImport, IMetaDataAssemblyImport, IDisposable
        {
            private readonly List<GCHandle> _pinned = [];

            public void Dispose()
            {
                foreach (GCHandle handle in _pinned)
                {
                    handle.Free();
                }
                _pinned.Clear();
            }

            public int GetTypeDefProps(uint td, char* szTypeDef, uint cchTypeDef, uint* pchTypeDef, uint* pdwTypeDefFlags, uint* ptkExtends)
            {
                TypeDefinition type = reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle((int)(td & 0x00ffffff)));
                string name = FormatQualifiedName(type.Namespace, type.Name);
                WriteString(name, szTypeDef, cchTypeDef, pchTypeDef);
                if (pdwTypeDefFlags is not null)
                {
                    *pdwTypeDefFlags = (uint)type.Attributes;
                }
                if (ptkExtends is not null)
                {
                    *ptkExtends = (uint)MetadataTokens.GetToken(type.BaseType);
                }
                return 0;
            }

            public int GetTypeRefProps(uint tr, uint* ptkResolutionScope, char* szName, uint cchName, uint* pchName)
            {
                TypeReference type = reader.GetTypeReference(MetadataTokens.TypeReferenceHandle((int)(tr & 0x00ffffff)));
                if (ptkResolutionScope is not null)
                {
                    *ptkResolutionScope = (uint)MetadataTokens.GetToken(type.ResolutionScope);
                }
                WriteString(FormatQualifiedName(type.Namespace, type.Name), szName, cchName, pchName);
                return 0;
            }

            public int GetNestedClassProps(uint tdNestedClass, uint* ptdEnclosingClass)
            {
                TypeDefinition type = reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle((int)(tdNestedClass & 0x00ffffff)));
                TypeDefinitionHandle declaring = type.GetDeclaringType();
                if (declaring.IsNil)
                {
                    return unchecked((int)0x80131130);
                }
                if (ptdEnclosingClass is not null)
                {
                    *ptdEnclosingClass = (uint)MetadataTokens.GetToken(declaring);
                }
                return 0;
            }

            public int GetMethodProps(uint mb, uint* pClass, char* szMethod, uint cchMethod, uint* pchMethod, uint* pdwAttr, byte** ppvSigBlob, uint* pcbSigBlob, uint* pulCodeRVA, uint* pdwImplFlags)
            {
                MethodDefinition method = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle((int)(mb & 0x00ffffff)));
                if (pClass is not null)
                {
                    *pClass = (uint)MetadataTokens.GetToken(method.GetDeclaringType());
                }
                WriteString(reader.GetString(method.Name), szMethod, cchMethod, pchMethod);
                if (pdwAttr is not null)
                {
                    *pdwAttr = (uint)method.Attributes;
                }
                WriteBlob(reader.GetBlobBytes(method.Signature), ppvSigBlob, pcbSigBlob);
                if (pulCodeRVA is not null)
                {
                    *pulCodeRVA = (uint)method.RelativeVirtualAddress;
                }
                if (pdwImplFlags is not null)
                {
                    *pdwImplFlags = (uint)method.ImplAttributes;
                }
                return 0;
            }

            public int GetFieldProps(uint mb, uint* pClass, char* szField, uint cchField, uint* pchField, uint* pdwAttr, byte** ppvSigBlob, uint* pcbSigBlob, uint* pdwCPlusTypeFlag, void** ppValue, uint* pcchValue)
            {
                FieldDefinition field = reader.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle((int)(mb & 0x00ffffff)));
                if (pClass is not null)
                {
                    *pClass = (uint)MetadataTokens.GetToken(field.GetDeclaringType());
                }
                WriteString(reader.GetString(field.Name), szField, cchField, pchField);
                if (pdwAttr is not null)
                {
                    *pdwAttr = (uint)field.Attributes;
                }
                WriteBlob(reader.GetBlobBytes(field.Signature), ppvSigBlob, pcbSigBlob);
                return 0;
            }

            public int GetMemberRefProps(uint mr, uint* ptk, char* szMember, uint cchMember, uint* pchMember, byte** ppvSigBlob, uint* pbSig)
            {
                MemberReference member = reader.GetMemberReference(MetadataTokens.MemberReferenceHandle((int)(mr & 0x00ffffff)));
                if (ptk is not null)
                {
                    *ptk = (uint)MetadataTokens.GetToken(member.Parent);
                }
                WriteString(reader.GetString(member.Name), szMember, cchMember, pchMember);
                WriteBlob(reader.GetBlobBytes(member.Signature), ppvSigBlob, pbSig);
                return 0;
            }

            public int GetTypeSpecFromToken(uint typespec, byte** ppvSig, uint* pcbSig)
            {
                TypeSpecification spec = reader.GetTypeSpecification(MetadataTokens.TypeSpecificationHandle((int)(typespec & 0x00ffffff)));
                WriteBlob(reader.GetBlobBytes(spec.Signature), ppvSig, pcbSig);
                return 0;
            }

            public int GetUserString(uint stk, char* szString, uint cchString, uint* pchString)
            {
                string value = reader.GetUserString(MetadataTokens.UserStringHandle((int)(stk & 0x00ffffff)));
                if (pchString is not null)
                {
                    *pchString = (uint)value.Length;
                }
                if (szString is not null && cchString > 0)
                {
                    int copy = Math.Min(value.Length, (int)cchString);
                    value.AsSpan(0, copy).CopyTo(new Span<char>(szString, copy));
                }
                return 0;
            }

            public int GetModuleRefProps(uint mur, char* szName, uint cchName, uint* pchName)
            {
                ModuleReference mod = reader.GetModuleReference(MetadataTokens.ModuleReferenceHandle((int)(mur & 0x00ffffff)));
                WriteString(reader.GetString(mod.Name), szName, cchName, pchName);
                return 0;
            }

            public int GetAssemblyRefProps(uint mdar, byte** ppbPublicKeyOrToken, uint* pcbPublicKeyOrToken, char* szName, uint cchName, uint* pchName, ASSEMBLYMETADATA* pMetaData, byte** ppbHashValue, uint* pcbHashValue, uint* pdwAssemblyRefFlags)
            {
                AssemblyReference asm = reader.GetAssemblyReference(MetadataTokens.AssemblyReferenceHandle((int)(mdar & 0x00ffffff)));
                WriteString(reader.GetString(asm.Name), szName, cchName, pchName);
                return 0;
            }

            private string FormatQualifiedName(StringHandle ns, StringHandle name) =>
                ns.IsNil ? reader.GetString(name) : $"{reader.GetString(ns)}.{reader.GetString(name)}";

            private static void WriteString(string value, char* buffer, uint capacity, uint* needed)
            {
                if (needed is not null)
                {
                    *needed = (uint)(value.Length + 1);
                }
                if (buffer is not null && capacity > 0)
                {
                    int copy = Math.Min(value.Length, (int)capacity - 1);
                    value.AsSpan(0, copy).CopyTo(new Span<char>(buffer, copy));
                    buffer[copy] = '\0';
                }
            }

            private void WriteBlob(byte[] bytes, byte** ppvSig, uint* pcbSig)
            {
                if (ppvSig is not null)
                {
                    GCHandle handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                    _pinned.Add(handle);
                    *ppvSig = (byte*)handle.AddrOfPinnedObject();
                }
                if (pcbSig is not null)
                {
                    *pcbSig = (uint)bytes.Length;
                }
            }

            public void CloseEnum(nint hEnum) => throw new NotImplementedException();
            public int CountEnum(nint hEnum, uint* pulCount) => throw new NotImplementedException();
            public int ResetEnum(nint hEnum, uint ulPos) => throw new NotImplementedException();
            public int EnumTypeDefs(nint* phEnum, uint* rTypeDefs, uint cMax, uint* pcTypeDefs) => throw new NotImplementedException();
            public int EnumInterfaceImpls(nint* phEnum, uint td, uint* rImpls, uint cMax, uint* pcImpls) => throw new NotImplementedException();
            public int EnumTypeRefs(nint* phEnum, uint* rTypeRefs, uint cMax, uint* pcTypeRefs) => throw new NotImplementedException();
            public int FindTypeDefByName(char* szTypeDef, uint tkEnclosingClass, uint* ptd) => throw new NotImplementedException();
            public int GetScopeProps(char* szName, uint cchName, uint* pchName, Guid* pmvid) => throw new NotImplementedException();
            public int GetModuleFromScope(uint* pmd) => throw new NotImplementedException();
            public int GetInterfaceImplProps(uint iiImpl, uint* pClass, uint* ptkIface) => throw new NotImplementedException();
            public int ResolveTypeRef(uint tr, Guid* riid, void** ppIScope, uint* ptd) => throw new NotImplementedException();
            public int EnumMembers(nint* phEnum, uint cl, uint* rMembers, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumMembersWithName(nint* phEnum, uint cl, char* szName, uint* rMembers, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumMethods(nint* phEnum, uint cl, uint* rMethods, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumMethodsWithName(nint* phEnum, uint cl, char* szName, uint* rMethods, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumFields(nint* phEnum, uint cl, uint* rFields, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumFieldsWithName(nint* phEnum, uint cl, char* szName, uint* rFields, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumParams(nint* phEnum, uint mb, uint* rParams, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumMemberRefs(nint* phEnum, uint tkParent, uint* rMemberRefs, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumMethodImpls(nint* phEnum, uint td, uint* rMethodBody, uint* rMethodDecl, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumPermissionSets(nint* phEnum, uint tk, uint dwActions, uint* rPermission, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int FindMember(uint td, char* szName, byte* pvSigBlob, uint cbSigBlob, uint* pmb) => throw new NotImplementedException();
            public int FindMethod(uint td, char* szName, byte* pvSigBlob, uint cbSigBlob, uint* pmb) => throw new NotImplementedException();
            public int FindField(uint td, char* szName, byte* pvSigBlob, uint cbSigBlob, uint* pmb) => throw new NotImplementedException();
            public int FindMemberRef(uint td, char* szName, byte* pvSigBlob, uint cbSigBlob, uint* pmr) => throw new NotImplementedException();
            public int GetMemberProps(uint mb, uint* pClass, char* szMember, uint cchMember, uint* pchMember, uint* pdwAttr, byte** ppvSigBlob, uint* pcbSigBlob, uint* pulCodeRVA, uint* pdwImplFlags, uint* pdwCPlusTypeFlag, void** ppValue, uint* pcchValue) => throw new NotImplementedException();
            public int GetPropertyProps(uint prop, uint* pClass, char* szProperty, uint cchProperty, uint* pchProperty, uint* pdwPropFlags, byte** ppvSig, uint* pbSig, uint* pdwCPlusTypeFlag, void** ppDefaultValue, uint* pcchDefaultValue, uint* pmdSetter, uint* pmdGetter, uint* rmdOtherMethod, uint cMax, uint* pcOtherMethod) => throw new NotImplementedException();
            public int GetParamProps(uint tk, uint* pmd, uint* pulSequence, char* szName, uint cchName, uint* pchName, uint* pdwAttr, uint* pdwCPlusTypeFlag, void** ppValue, uint* pcchValue) => throw new NotImplementedException();
            public int GetCustomAttributeByName(uint tkObj, char* szName, void** ppData, uint* pcbData) => throw new NotImplementedException();
            public int IsValidToken(uint tk) => throw new NotImplementedException();
            public int GetNativeCallConvFromSig(void* pvSig, uint cbSig, uint* pCallConv) => throw new NotImplementedException();
            public int IsGlobal(uint pd, int* pbGlobal) => throw new NotImplementedException();
            public int EnumEvents(nint* phEnum, uint td, uint* rEvents, uint cMax, uint* pcEvents) => throw new NotImplementedException();
            public int GetEventProps(uint ev, uint* pClass, char* szEvent, uint cchEvent, uint* pchEvent, uint* pdwEventFlags, uint* ptkEventType, uint* pmdAddOn, uint* pmdRemoveOn, uint* pmdFire, uint* rmdOtherMethod, uint cMax, uint* pcOtherMethod) => throw new NotImplementedException();
            public int EnumMethodSemantics(nint* phEnum, uint mb, uint* rEventProp, uint cMax, uint* pcEventProp) => throw new NotImplementedException();
            public int GetMethodSemantics(uint mb, uint tkEventProp, uint* pdwSemanticsFlags) => throw new NotImplementedException();
            public int GetClassLayout(uint td, uint* pdwPackSize, void* rFieldOffset, uint cMax, uint* pcFieldOffset, uint* pulClassSize) => throw new NotImplementedException();
            public int GetFieldMarshal(uint tk, byte** ppvNativeType, uint* pcbNativeType) => throw new NotImplementedException();
            public int GetRVA(uint tk, uint* pulCodeRVA, uint* pdwImplFlags) => throw new NotImplementedException();
            public int GetPermissionSetProps(uint pm, uint* pdwAction, void** ppvPermission, uint* pcbPermission) => throw new NotImplementedException();
            public int GetSigFromToken(uint mdSig, byte** ppvSig, uint* pcbSig) => throw new NotImplementedException();
            public int EnumModuleRefs(nint* phEnum, uint* rModuleRefs, uint cMax, uint* pcModuleRefs) => throw new NotImplementedException();
            public int GetNameFromToken(uint tk, byte** pszUtf8NamePtr) => throw new NotImplementedException();
            public int EnumUnresolvedMethods(nint* phEnum, uint* rMethods, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumTypeSpecs(nint* phEnum, uint* rTypeSpecs, uint cMax, uint* pcTypeSpecs) => throw new NotImplementedException();
            public int GetPinvokeMap(uint tk, uint* pdwMappingFlags, char* szImportName, uint cchImportName, uint* pchImportName, uint* ptkImportDLL) => throw new NotImplementedException();
            public int EnumSignatures(nint* phEnum, uint* rSignatures, uint cMax, uint* pcSignatures) => throw new NotImplementedException();
            public int EnumUserStrings(nint* phEnum, uint* rStrings, uint cMax, uint* pcStrings) => throw new NotImplementedException();
            public int GetParamForMethodIndex(uint md, uint ulParamSeq, uint* ppd) => throw new NotImplementedException();
            public int EnumCustomAttributes(nint* phEnum, uint tk, uint tkType, uint* rCustomAttributes, uint cMax, uint* pcCustomAttributes) => throw new NotImplementedException();
            public int GetCustomAttributeProps(uint cv, uint* ptkObj, uint* ptkType, void** ppBlob, uint* pcbSize) => throw new NotImplementedException();
            public int FindTypeRef(uint tkResolutionScope, char* szName, uint* ptr) => throw new NotImplementedException();
            public int EnumProperties(nint* phEnum, uint td, uint* rProperties, uint cMax, uint* pcProperties) => throw new NotImplementedException();
            public int GetAssemblyProps(uint mda, byte** ppbPublicKey, uint* pcbPublicKey, uint* pulHashAlgId, char* szName, uint cchName, uint* pchName, ASSEMBLYMETADATA* pMetaData, uint* pdwAssemblyFlags) => throw new NotImplementedException();
            public int GetFileProps(uint mdf, char* szName, uint cchName, uint* pchName, byte** ppbHashValue, uint* pcbHashValue, uint* pdwFileFlags) => throw new NotImplementedException();
            public int GetExportedTypeProps(uint mdct, char* szName, uint cchName, uint* pchName, uint* ptkImplementation, uint* ptkTypeDef, uint* pdwExportedTypeFlags) => throw new NotImplementedException();
            public int GetManifestResourceProps(uint mdmr, char* szName, uint cchName, uint* pchName, uint* ptkImplementation, uint* pdwOffset, uint* pdwResourceFlags) => throw new NotImplementedException();
            public int EnumAssemblyRefs(nint* phEnum, uint* rAssemblyRefs, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumFiles(nint* phEnum, uint* rFiles, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumExportedTypes(nint* phEnum, uint* rExportedTypes, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int EnumManifestResources(nint* phEnum, uint* rManifestResources, uint cMax, uint* pcTokens) => throw new NotImplementedException();
            public int GetAssemblyFromScope(uint* ptkAssembly) => throw new NotImplementedException();
            public int FindExportedTypeByName(char* szName, uint mdtExportedType, uint* ptkExportedType) => throw new NotImplementedException();
            public int FindManifestResourceByName(char* szName, uint* ptkManifestResource) => throw new NotImplementedException();
            public int FindAssembliesByName(char* szAppBase, char* szPrivateBin, char* szAssemblyName, nint* ppIUnk, uint cMax, uint* pcAssemblies) => throw new NotImplementedException();
        }
    }
}
