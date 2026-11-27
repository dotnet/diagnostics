// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using Microsoft.Diagnostics.DebugServices;
using Xunit;

namespace Microsoft.Diagnostics.ExtensionCommands.UnitTests
{
    public sealed class SosIlDecoderTests
    {
        [Fact]
        public void DecodesSignedOperandsWideOpcodesAndBackwardBranches()
        {
            byte[] code = [0x1f, 0xff, 0x21, 0, 0, 0, 0, 1, 0, 0, 0, 0xfe, 0x0c, 0x34, 0x12, 0x2b, 0xef];
            Assert.Equal(
                ["IL_0000: ldc.i4.s -1", "IL_0002: ldc.i8 4294967296", "IL_000b: ldloc VAR OR ARG 4660", "IL_000f: br.s IL_0000"],
                Decode(code));
        }

        [Fact]
        public void SwitchTargetsAreRelativeToTheEndOfTheTable()
        {
            byte[] code = [0x45, 2, 0, 0, 0, 0xf3, 0xff, 0xff, 0xff, 0, 0, 0, 0, 0x2a];
            Assert.Equal(["IL_0000: switch (IL_0000, IL_000d)", "IL_000d: ret "], Decode(code));
        }

        [Fact]
        public void PassesTokensToAnOptionalResolver()
        {
            byte[] code = [0x72, 0x2a, 0, 0, 0x70];
            Assert.Equal(["IL_0000: ldstr TOKEN 7000002a"], Decode(code));
            Assert.Equal(["IL_0000: ldstr \"heap\""], Decode(code, token =>
            {
                Assert.Equal(0x7000002au, token);
                return "\"heap\"";
            }));
        }

        [Fact]
        public void ReadsAnExceptionSectionAndRendersItsBoundaries()
        {
            byte[] header = [0x0b, 0x30, 8, 0, 3, 0, 0, 0, 0, 0, 0, 0];
            Assert.Equal(new SosIlDecoder.Header(12, 3, true), SosIlDecoder.Header.Read(header));
            Assert.Equal(new SosIlDecoder.Header(1, 3, false), SosIlDecoder.Header.Read([0x0e]));

            byte[] section = [1, 16, 0, 0, 2, 0, 0, 0, 1, 1, 0, 1, 0, 0, 0, 0];
            List<SosIlDecoder.ExceptionRegion> regions = new();
            SosIlDecoder.Section.Read(section).ReadRegions(section, 3, regions);
            List<string> lines = new();
            SosIlDecoder.Decode([0, 0xdc, 0x2a], null, regions, lines.Add, TestContext.Current.CancellationToken);
            Assert.Equal(
                [".try", "{", "  IL_0000: nop ", "} // end .try", ".finally", "{", "  IL_0001: endfinally ", "} // end .finally", "IL_0002: ret "],
                lines);
        }

        [Fact]
        public void RejectsTruncatedOpcodesOperandsAndSwitchTables()
        {
            Assert.Throws<DiagnosticsException>(() => Decode([0xfe]));
            Assert.Throws<DiagnosticsException>(() => Decode([0x28, 1, 2, 3]));
            Assert.Throws<DiagnosticsException>(() => Decode([0x45, 0xff, 0xff, 0xff, 0x7f]));
        }

        private static List<string> Decode(byte[] code, Func<uint, string> resolve = null)
        {
            List<string> lines = new();
            SosIlDecoder.Decode(code, resolve, [], lines.Add, TestContext.Current.CancellationToken);
            return lines;
        }
    }
}
