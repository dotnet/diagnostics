// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

[GeneratedComClass]
internal sealed partial class ClrNotificationSink(IClrNotificationHandler handler) : IXCLRDataExceptionNotification5
{
    public bool ShouldStop { get; private set; }

    public unsafe bool Translate(IXCLRDataProcess process, EXCEPTION_RECORD64 notification)
    {
        ShouldStop = false;
        int hr = process.TranslateExceptionRecordToNotification(&notification, this);
        if (hr < 0)
        {
            throw new DiagnosticsException($"Unable to decode CLR notification: {hr:X8}");
        }
        return ShouldStop;
    }

    public int OnCodeGenerated(IXCLRDataMethodInstance? method) => Emit(handler.OnCodeGenerated(method));
    public int OnCodeDiscarded(IXCLRDataMethodInstance? method) => Emit(handler.OnCodeDiscarded(method));
    public int OnProcessExecution(uint state) => Emit(handler.OnProcessExecution(state));
    public unsafe int OnTaskExecution(void* task, uint state) => Emit(handler.OnTaskExecution((nuint)task, state));
    public int OnModuleLoaded(IXCLRDataModule? module) => Emit(handler.OnModuleLoaded(module));
    public int OnModuleUnloaded(IXCLRDataModule? module) => Emit(handler.OnModuleUnloaded(module));
    public unsafe int OnTypeLoaded(void* type) => Emit(handler.OnTypeLoaded((nuint)type));
    public unsafe int OnTypeUnloaded(void* type) => Emit(handler.OnTypeUnloaded((nuint)type));
    public unsafe int OnAppDomainLoaded(void* domain) => Emit(handler.OnAppDomainLoaded((nuint)domain));
    public unsafe int OnAppDomainUnloaded(void* domain) => Emit(handler.OnAppDomainUnloaded((nuint)domain));
    public int OnException(IXCLRDataExceptionState? exception) => Emit(handler.OnException(exception));
    public int OnGcEvent(GcEvtArgs args) => Emit(handler.OnGcEvent(args));
    public int ExceptionCatcherEnter(IXCLRDataMethodInstance? method, uint offset) => Emit(handler.ExceptionCatcherEnter(method, offset));
    public int OnCodeGenerated2(IXCLRDataMethodInstance? method, ClrDataAddress address) => Emit(handler.OnCodeGenerated2(method, address));

    private int Emit(bool stop)
    {
        ShouldStop |= stop;
        return 0;
    }
}
