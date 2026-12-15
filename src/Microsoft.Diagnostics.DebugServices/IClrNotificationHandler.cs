// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using Microsoft.Diagnostics.DataContractReader.Legacy;

namespace Microsoft.Diagnostics.DebugServices;

/// <summary>
/// Receives DAC notifications synchronously. DAC objects passed to these methods are borrowed
/// and must not be retained. Returning true requests a debugger stop.
/// </summary>
public interface IClrNotificationHandler
{
    bool OnRuntimeLoaded() => false;
    bool OnCodeGenerated(IXCLRDataMethodInstance? method) => false;
    bool OnCodeDiscarded(IXCLRDataMethodInstance? method) => false;
    bool OnProcessExecution(uint state) => false;
    bool OnTaskExecution(nuint task, uint state) => false;
    bool OnModuleLoaded(IXCLRDataModule? module) => false;
    bool OnModuleUnloaded(IXCLRDataModule? module) => false;
    bool OnTypeLoaded(nuint type) => false;
    bool OnTypeUnloaded(nuint type) => false;
    bool OnAppDomainLoaded(nuint domain) => false;
    bool OnAppDomainUnloaded(nuint domain) => false;
    bool OnException(IXCLRDataExceptionState? exception) => false;
    bool OnGcEvent(GcEvtArgs args) => false;
    bool ExceptionCatcherEnter(IXCLRDataMethodInstance? method, uint offset) => false;
    bool OnCodeGenerated2(IXCLRDataMethodInstance? method, ClrDataAddress nativeCodeLocation) => false;
}
