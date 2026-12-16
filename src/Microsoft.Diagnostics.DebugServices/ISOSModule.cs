// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.Diagnostics.DebugServices
{
    /// <summary>
    /// Provides the directory containing the loaded SOS module.
    /// </summary>
    public interface ISOSModule
    {
        string SOSPath { get; }

        void FlushCheck();
    }
}
