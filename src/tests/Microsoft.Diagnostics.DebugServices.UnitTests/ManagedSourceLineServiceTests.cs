// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Xunit;

namespace Microsoft.Diagnostics.DebugServices.UnitTests;

public class ManagedSourceLineServiceTests
{
    [Theory]
    [InlineData(Architecture.X86, 1)]
    [InlineData(Architecture.X64, 1)]
    [InlineData(Architecture.Arm, 2)]
    [InlineData(Architecture.Arm64, 4)]
    [InlineData((Architecture)6, 4)] // LoongArch64
    [InlineData((Architecture)9, 4)] // RiscV64
    public void ReturnAddressStaysWithinNativeMethod(Architecture architecture, int adjustment)
    {
        const ulong start = 0x1000;
        ulong firstReturn = start + (uint)adjustment;

        Assert.Equal(start, ManagedSourceLineService.GetCallSiteAddress(firstReturn, start, architecture));
        Assert.Equal(start + 16, ManagedSourceLineService.GetCallSiteAddress(firstReturn + 16, start, architecture));
        Assert.Equal(firstReturn - 1, ManagedSourceLineService.GetCallSiteAddress(firstReturn - 1, start, architecture));
        Assert.Equal(start, ManagedSourceLineService.GetCallSiteAddress(start, start, architecture));
        Assert.Equal(start - 1, ManagedSourceLineService.GetCallSiteAddress(start - 1, start, architecture));
    }
}
