// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.DebugServices.Implementation;

public abstract class ClrNotificationServiceBase(IContextService context) : IClrNotificationService
{
    protected const uint ClrNotificationException = 0xE0444143;

    private enum ServiceState
    {
        Stopped,
        WaitingForRuntime,
        Started,
    }

    private readonly Dictionary<string, HandlerRegistration> _handlers = new(StringComparer.Ordinal);
    private ServiceState _state;
    private CLRDataOtherNotifyFlag _appliedOtherFlags;
    private ClrGcNotificationGeneration _appliedGcGenerations;
    private int _dispatchDepth;
    private bool _pendingFlagSync;

    protected bool IsWaitingForRuntime => _state == ServiceState.WaitingForRuntime;
    protected bool HasHandlers => _handlers.Count > 0;

    public bool HasHandler(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return _handlers.ContainsKey(name);
    }

    public void SetHandler(
        string name,
        IClrNotificationHandler handler,
        CLRDataOtherNotifyFlag flags = 0,
        ClrGcNotificationGeneration gcGenerations = ClrGcNotificationGeneration.None)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(handler);

        HandlerRegistration registration = new(handler, flags, gcGenerations);
        if (TryGetCurrentClrDataProcess(out IXCLRDataProcess? process))
        {
            (CLRDataOtherNotifyFlag desiredOther, ClrGcNotificationGeneration desiredGc) = GetDesiredFlags(name, registration);
            SyncFlags(process, desiredOther, desiredGc);
            _handlers[name] = registration;
            if (_state != ServiceState.Started)
            {
                Start();
                _state = ServiceState.Started;
            }
        }
        else
        {
            if (_state == ServiceState.Stopped)
            {
                StartWaitingForRuntime();
                _state = ServiceState.WaitingForRuntime;
            }
            _handlers[name] = registration;
        }
    }

    public bool RemoveHandler(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!_handlers.Remove(name))
        {
            return false;
        }

        // Defer flag updates and avoid tearing down native callbacks while dispatching inside
        // a debugger event callback (DbgEng Exception / LLDB ExceptionBreakpointCallback).
        if (_dispatchDepth > 0)
        {
            _pendingFlagSync = true;
            return true;
        }

        try
        {
            if (_state == ServiceState.Started && TryGetCurrentClrDataProcess(out IXCLRDataProcess? process))
            {
                (CLRDataOtherNotifyFlag desiredOther, ClrGcNotificationGeneration desiredGc) = GetDesiredFlags();
                SyncFlags(process, desiredOther, desiredGc);
            }
        }
        finally
        {
            if (_handlers.Count == 0)
            {
                StopCurrentState();
            }
        }
        return true;
    }

    public void Dispose()
    {
        _handlers.Clear();
        if (_state == ServiceState.Started)
        {
            try
            {
                if (TryGetCurrentClrDataProcess(out IXCLRDataProcess? process))
                {
                    SyncFlags(process, 0, ClrGcNotificationGeneration.None);
                }
            }
            catch (DiagnosticsException)
            {
                // The target or runtime may already be gone during disposal.
            }
        }
        StopCurrentState();
    }

    protected abstract void Start();
    protected abstract void Stop();
    protected virtual void StartWaitingForRuntime() =>
        throw new DiagnosticsException("A loaded managed runtime is required for CLR notifications.");
    protected virtual void StopWaitingForRuntime() { }

    protected bool HandleRuntimeLoaded()
    {
        if (_state != ServiceState.WaitingForRuntime || _handlers.Count == 0)
        {
            return false;
        }

        context.GetCurrentTarget()?.Flush();
        if (!TryGetCurrentClrDataProcess(out IXCLRDataProcess? process))
        {
            return false;
        }

        (CLRDataOtherNotifyFlag desiredOther, ClrGcNotificationGeneration desiredGc) = GetDesiredFlags();
        SyncFlags(process, desiredOther, desiredGc);
        Start();
        _state = ServiceState.Started;

        bool shouldStop = false;
        HandlerRegistration[] snapshot = [.. _handlers.Values];
        _dispatchDepth++;
        try
        {
            foreach (HandlerRegistration registration in snapshot)
            {
                shouldStop |= registration.Handler.OnRuntimeLoaded();
            }
        }
        finally
        {
            EndDispatch(process);
        }
        return shouldStop;
    }

    protected bool DispatchNotification(IXCLRDataProcess process, EXCEPTION_RECORD64 notification)
    {
        if (_handlers.Count == 0)
        {
            return false;
        }
        HandlerRegistration[] snapshot = [.. _handlers.Values];
        _dispatchDepth++;
        try
        {
            return new ClrNotificationSink(new CompositeHandler(snapshot)).Translate(process, notification);
        }
        finally
        {
            EndDispatch(process);
        }
    }

    private void EndDispatch(IXCLRDataProcess process)
    {
        if (--_dispatchDepth == 0 && _pendingFlagSync)
        {
            _pendingFlagSync = false;
            if (_state == ServiceState.Started)
            {
                (CLRDataOtherNotifyFlag desiredOther, ClrGcNotificationGeneration desiredGc) = GetDesiredFlags();
                SyncFlags(process, desiredOther, desiredGc);
            }
        }
    }

    protected virtual bool TryGetCurrentClrDataProcess([NotNullWhen(true)] out IXCLRDataProcess? process)
    {
        IRuntime? runtime = context.GetCurrentRuntime();
        RuntimeWrapper? wrapper = runtime?.Services.GetService<RuntimeWrapper>();
        if (wrapper is null || wrapper.GetClrDataProcess(out IXCLRDataProcess clrDataProcess) < 0 || clrDataProcess is null)
        {
            process = null;
            return false;
        }
        process = clrDataProcess;
        return true;
    }

    protected IXCLRDataProcess GetCurrentClrDataProcess()
    {
        if (TryGetCurrentClrDataProcess(out IXCLRDataProcess? process))
        {
            return process;
        }
        throw new DiagnosticsException("A loaded managed runtime is required for CLR notifications.");
    }

    protected static unsafe EXCEPTION_RECORD64 CreateNotificationRecord(ClrDataAddress[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length > EXCEPTION_RECORD64.ExceptionMaximumParameters)
        {
            throw new ArgumentOutOfRangeException(nameof(arguments));
        }
        EXCEPTION_RECORD64 notification = new() { ExceptionCode = ClrNotificationException };
        for (int i = 0; i < arguments.Length; i++)
        {
            notification.ExceptionInformation[i] = arguments[i];
        }
        return notification;
    }

    private (CLRDataOtherNotifyFlag Other, ClrGcNotificationGeneration Gc) GetDesiredFlags(
        string? overrideName = null,
        HandlerRegistration overrideRegistration = default)
    {
        CLRDataOtherNotifyFlag other = overrideName is not null ? overrideRegistration.Flags : 0;
        ClrGcNotificationGeneration gc = overrideName is not null ? overrideRegistration.GcGenerations : ClrGcNotificationGeneration.None;
        foreach ((string key, HandlerRegistration registration) in _handlers)
        {
            if (overrideName is not null && string.Equals(key, overrideName, StringComparison.Ordinal))
            {
                continue;
            }
            other |= registration.Flags;
            gc |= registration.GcGenerations;
        }
        return (other, gc);
    }

    private void SyncFlags(IXCLRDataProcess process, CLRDataOtherNotifyFlag desiredOther, ClrGcNotificationGeneration desiredGc)
    {
        CLRDataOtherNotifyFlag previousOther = _appliedOtherFlags;
        if (desiredOther != _appliedOtherFlags)
        {
            SetOtherNotificationFlags(process, desiredOther);
        }

        if (desiredGc != _appliedGcGenerations)
        {
            try
            {
                SetGcNotifications(process, desiredGc);
            }
            catch
            {
                if (_appliedOtherFlags != previousOther)
                {
                    try
                    {
                        SetOtherNotificationFlags(process, previousOther);
                    }
                    catch (DiagnosticsException)
                    {
                        // Best-effort rollback of previously applied flags.
                    }
                }
                throw;
            }
        }
    }

    private void SetOtherNotificationFlags(IXCLRDataProcess process, CLRDataOtherNotifyFlag desired)
    {
        int hr = process.SetOtherNotificationFlags((uint)desired);
        if (hr < 0)
        {
            throw new DiagnosticsException($"Unable to update CLR notification flags: {hr:X8}");
        }
        _appliedOtherFlags = desired;
    }

    private void SetGcNotifications(IXCLRDataProcess process, ClrGcNotificationGeneration desired)
    {
        if (process is not IXCLRDataProcess2 process2)
        {
            throw new DiagnosticsException("Your version of the runtime/DAC do not support GC notifications.");
        }

        // SetGcNotification ORs non-zero masks into the runtime's flags and only clears on 0.
        if ((_appliedGcGenerations & ~desired) != 0)
        {
            int hr = process2.SetGcNotification(new GcEvtArgs
            {
                type = GcEvtArgs.GcEvt_t.GC_MARK_END,
                condemnedGeneration = 0,
            });
            if (hr < 0)
            {
                throw new DiagnosticsException($"Unable to update CLR GC notifications: {hr:X8}");
            }
            _appliedGcGenerations = ClrGcNotificationGeneration.None;
        }

        if (desired != ClrGcNotificationGeneration.None)
        {
            int hr = process2.SetGcNotification(new GcEvtArgs
            {
                type = GcEvtArgs.GcEvt_t.GC_MARK_END,
                condemnedGeneration = (int)desired,
            });
            if (hr < 0)
            {
                throw new DiagnosticsException($"Unable to update CLR GC notifications: {hr:X8}");
            }
            _appliedGcGenerations = desired;
        }
    }

    private void StopCurrentState()
    {
        ServiceState previous = _state;
        _state = ServiceState.Stopped;
        if (previous == ServiceState.WaitingForRuntime)
        {
            StopWaitingForRuntime();
        }
        else if (previous == ServiceState.Started)
        {
            Stop();
        }
    }

    private readonly record struct HandlerRegistration(
        IClrNotificationHandler Handler,
        CLRDataOtherNotifyFlag Flags,
        ClrGcNotificationGeneration GcGenerations);

    private sealed class CompositeHandler(HandlerRegistration[] handlers) : IClrNotificationHandler
    {
        public bool OnCodeGenerated(IXCLRDataMethodInstance? method) => FanOut(h => h.OnCodeGenerated(method));
        public bool OnCodeDiscarded(IXCLRDataMethodInstance? method) => FanOut(h => h.OnCodeDiscarded(method));
        public bool OnProcessExecution(uint state) => FanOut(h => h.OnProcessExecution(state));
        public bool OnTaskExecution(nuint task, uint state) => FanOut(h => h.OnTaskExecution(task, state));
        public bool OnModuleLoaded(IXCLRDataModule? module) => FanOut(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD, h => h.OnModuleLoaded(module));
        public bool OnModuleUnloaded(IXCLRDataModule? module) => FanOut(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD, h => h.OnModuleUnloaded(module));
        public bool OnTypeLoaded(nuint type) => FanOut(h => h.OnTypeLoaded(type));
        public bool OnTypeUnloaded(nuint type) => FanOut(h => h.OnTypeUnloaded(type));
        public bool OnAppDomainLoaded(nuint domain) => FanOut(h => h.OnAppDomainLoaded(domain));
        public bool OnAppDomainUnloaded(nuint domain) => FanOut(h => h.OnAppDomainUnloaded(domain));
        public bool OnException(IXCLRDataExceptionState? exception) => FanOut(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION, h => h.OnException(exception));
        public bool OnGcEvent(GcEvtArgs args)
        {
            bool shouldStop = false;
            foreach (HandlerRegistration registration in handlers)
            {
                if (args.type == GcEvtArgs.GcEvt_t.GC_MARK_END &&
                    ((int)registration.GcGenerations & args.condemnedGeneration) != 0)
                {
                    shouldStop |= registration.Handler.OnGcEvent(args);
                }
            }
            return shouldStop;
        }
        public bool ExceptionCatcherEnter(IXCLRDataMethodInstance? method, uint offset) => FanOut(CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_EXCEPTION_CATCH_ENTER, h => h.ExceptionCatcherEnter(method, offset));
        public bool OnCodeGenerated2(IXCLRDataMethodInstance? method, ClrDataAddress nativeCodeLocation) => FanOut(h => h.OnCodeGenerated2(method, nativeCodeLocation));

        private bool FanOut(Func<IClrNotificationHandler, bool> invoke)
        {
            bool shouldStop = false;
            foreach (HandlerRegistration registration in handlers)
            {
                shouldStop |= invoke(registration.Handler);
            }
            return shouldStop;
        }

        private bool FanOut(CLRDataOtherNotifyFlag requiredFlag, Func<IClrNotificationHandler, bool> invoke)
        {
            bool shouldStop = false;
            foreach (HandlerRegistration registration in handlers)
            {
                if ((registration.Flags & requiredFlag) != 0)
                {
                    shouldStop |= invoke(registration.Handler);
                }
            }
            return shouldStop;
        }
    }
}
