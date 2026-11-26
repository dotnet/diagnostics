// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace SOS.Hosting.DbgEng.Interop
{
    /// <summary>
    /// The fixed file version metadata supplied by the debugger for a module.
    /// </summary>
    public interface IModuleVersionInfo
    {
        bool TryGetFileVersion(out VS_FIXEDFILEINFO fileInfo);
    }
}
