// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests
{
    public sealed class SosIlMetadataTokensTests
    {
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
            SosIlMetadataTokens tokens = new(provider.GetMetadataReader());
            Assert.Equal("void Example.Counter::Use(class [*]Example.Counter)", tokens.Resolve((uint)MetadataTokens.GetToken(method)));
        }
    }
}
