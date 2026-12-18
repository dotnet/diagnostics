// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Threading;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests
{
    public class DacCommandHelpersTests
    {
        [Fact]
        public void WriteDacAddressLink_PlainWhenDmlDisabledAndNotForced()
        {
            RecordingConsoleService console = new(supportsDml: false);

            DacCommandHelpers.WriteDacAddressLink(console, new ClrDataAddress(0x12345678), pointerSize: 8, "DumpDomain", forceDml: false);

            Assert.Equal(OutputType.Default, console.LastType);
            Assert.Equal("0000000012345678", console.LastText);
        }

        [Fact]
        public void WriteDacAddressLink_EmitsDmlWhenForcedEvenIfSupportsDmlIsFalse()
        {
            RecordingConsoleService console = new(supportsDml: false);

            DacCommandHelpers.WriteDacAddressLink(console, new ClrDataAddress(0x12345678), pointerSize: 8, "DumpDomain", forceDml: true);

            Assert.Equal(OutputType.Dml, console.LastType);
            Assert.Equal("<exec cmd=\"!DumpDomain /d 0000000012345678\">0000000012345678</exec>", console.LastText);
        }

        [Fact]
        public void WriteDacAddressLink_EmitsDmlWhenSupportsDmlIsTrueAndNotForced()
        {
            RecordingConsoleService console = new(supportsDml: true);

            DacCommandHelpers.WriteDacAddressLink(console, new ClrDataAddress(0x12345678), pointerSize: 8, "DumpAssembly", forceDml: false);

            Assert.Equal(OutputType.Dml, console.LastType);
            Assert.Equal("<exec cmd=\"!DumpAssembly /d 0000000012345678\">0000000012345678</exec>", console.LastText);
        }

        [Fact]
        public void WriteDacAddressLink_ZeroAddressNeverEmitsDml()
        {
            RecordingConsoleService console = new(supportsDml: true);

            DacCommandHelpers.WriteDacAddressLink(console, new ClrDataAddress(0), pointerSize: 8, "DumpModule", forceDml: true);

            Assert.Equal(OutputType.Default, console.LastType);
            Assert.Equal("0000000000000000", console.LastText);
        }

        [Fact]
        public void WriteDacAddressLink_Formats32BitAddress()
        {
            RecordingConsoleService console = new(supportsDml: false);

            DacCommandHelpers.WriteDacAddressLink(console, new ClrDataAddress(0x12345678), pointerSize: 4, "DumpDomain", forceDml: true);

            Assert.Equal(OutputType.Dml, console.LastType);
            Assert.Equal("<exec cmd=\"!DumpDomain /d 12345678\">12345678</exec>", console.LastText);
        }

        private sealed class RecordingConsoleService : IConsoleService
        {
            public RecordingConsoleService(bool supportsDml) => SupportsDml = supportsDml;

            public bool SupportsDml { get; }

            public int WindowWidth => 0;

            public CancellationToken CancellationToken { get; set; }

            public OutputType LastType { get; private set; }

            public string? LastText { get; private set; }

            public void WriteString(OutputType type, OutputLevel level, string text)
            {
                LastType = type;
                LastText = text;
            }
        }
    }
}
