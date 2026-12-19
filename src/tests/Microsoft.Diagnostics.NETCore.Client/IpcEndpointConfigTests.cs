// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.TestHelpers;
using Xunit;

namespace Microsoft.Diagnostics.NETCore.Client
{
    public class IpcEndpointConfigTests
    {
        public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        public static bool IsUnix => !IsWindows;

        [ConditionalTheory(nameof(IsUnix))]
        [InlineData("/tmp/diag space/dotnet-diagnostic-123-456-socket,connect", "/tmp/diag space/dotnet-diagnostic-123-456-socket", true)]
        [InlineData("/Users/test/Library/Group Containers/group.app/dotnet-diagnostic-1-2-socket,connect", "/Users/test/Library/Group Containers/group.app/dotnet-diagnostic-1-2-socket", true)]
        [InlineData("/tmp/diag#dir/dotnet-diagnostic-123-456-socket,connect", "/tmp/diag#dir/dotnet-diagnostic-123-456-socket", true)]
        [InlineData("/tmp/diag%20literal/dotnet-diagnostic-123-456-socket,listen", "/tmp/diag%20literal/dotnet-diagnostic-123-456-socket", false)]
        [InlineData("uds:///tmp/diag space/myport.sock,connect", "/tmp/diag space/myport.sock", true)]
        [InlineData("file:///tmp/diag space/myport.sock,connect", "/tmp/diag space/myport.sock", true)]
        [InlineData("myport,connect", "myport", true)]
        public void Parse_UnixPathsAndUris_PreservesUnescapedPath(string configString, string expectedAddress, bool expectedConnect)
        {
            IpcEndpointConfig config = IpcEndpointConfig.Parse(configString);

            Assert.Equal(expectedAddress, config.Address);
            Assert.Equal(IpcEndpointConfig.TransportType.UnixDomainSocket, config.Transport);
            Assert.Equal(expectedConnect, config.IsConnectConfig);
        }

        [ConditionalTheory(nameof(IsWindows))]
        [InlineData(@"\\.\pipe\my pipe,connect", "my pipe", true)]
        [InlineData(@"\\.\pipe\my#pipe,listen", "my#pipe", false)]
        [InlineData("namedpipe://./pipe/my pipe,connect", "my pipe", true)]
        [InlineData("namedpipe:/pipe/my pipe,connect", "my pipe", true)]
        [InlineData("namedpipe:my pipe,connect", "my pipe", true)]
        [InlineData("myport,connect", "myport", true)]
        public void Parse_WindowsNamedPipes_PreservesUnescapedPath(string configString, string expectedAddress, bool expectedConnect)
        {
            IpcEndpointConfig config = IpcEndpointConfig.Parse(configString);

            Assert.Equal(expectedAddress, config.Address);
            Assert.Equal(IpcEndpointConfig.TransportType.NamedPipe, config.Transport);
            Assert.Equal(expectedConnect, config.IsConnectConfig);
        }

        [Fact]
        public void Parse_UnsupportedScheme_ThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => IpcEndpointConfig.Parse("http://localhost/port"));
        }
    }
}
