// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace Microsoft.Diagnostics.DebugServices;

[Flags]
public enum ClrGcNotificationGeneration
{
    None = 0,
    Gen0 = 1 << 0,
    Gen1 = 1 << 1,
    Gen2 = 1 << 2,
    Any = Gen0 | Gen1 | Gen2,
}

public interface IClrNotificationService : IDisposable
{
    bool HasHandler(string name);
    void SetHandler(
        string name,
        IClrNotificationHandler handler,
        CLRDataOtherNotifyFlag flags = 0,
        ClrGcNotificationGeneration gcGenerations = ClrGcNotificationGeneration.None);
    bool RemoveHandler(string name);
}
