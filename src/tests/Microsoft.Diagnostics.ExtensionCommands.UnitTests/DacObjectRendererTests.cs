// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using Microsoft.Diagnostics.DebugServices;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests;

public class DacObjectRendererTests
{
    [Theory]
    [InlineData(RuntimeType.Desktop, "4.8.10011.0")]
    [InlineData(RuntimeType.Desktop, null)]
    [InlineData(RuntimeType.NetCore, "4.700.22.55902")]
    [InlineData(RuntimeType.NetCore, "7.0.1023.36312")]
    public void DecodeThinLock_LegacyLayout(RuntimeType runtimeType, string? runtimeVersion)
    {
        Assert.Equal((1u, 2u), DacObjectRenderer.DecodeThinLock(0x00000801, new TestRuntime(runtimeType, runtimeVersion)));
    }

    [Theory]
    [InlineData("7.0.1123.42427")]
    [InlineData("8.0.23.53103")]
    [InlineData("10.0.1626.57010")]
    [InlineData("0.0")]
    [InlineData(null)]
    public void DecodeThinLock_WideLayout(string? runtimeVersion)
    {
        Assert.Equal((0x450u, 2u), DacObjectRenderer.DecodeThinLock(0x00020450, new TestRuntime(RuntimeType.NetCore, runtimeVersion)));
    }

    private sealed class TestRuntime(RuntimeType runtimeType, string? runtimeVersion) : IRuntime
    {
        public RuntimeType RuntimeType { get; } = runtimeType;
        public Version? RuntimeVersion { get; } = runtimeVersion is null ? null : Version.Parse(runtimeVersion);
        public int Id => throw new NotImplementedException();
        public ITarget Target => throw new NotImplementedException();
        public IServiceProvider Services => throw new NotImplementedException();
        public IModule RuntimeModule => throw new NotImplementedException();
        public string RuntimeModuleDirectory { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
        public string GetDacFilePath(out bool verifySignature) => throw new NotImplementedException();
        public int GetClrDataProcessFromCDac(out IntPtr clrDataProcess) => throw new NotImplementedException();
        public string GetDbiFilePath() => throw new NotImplementedException();
    }
}
