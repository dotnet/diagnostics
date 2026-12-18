// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands;

internal sealed class BpmdService(
    ITarget target,
    IMemoryService memory,
    IModuleService modules,
    IConsoleService console,
    IContextService context,
    IClrNotificationService notifications) : IClrNotificationHandler
{
    private const string HandlerName = "bpmd";

    private readonly List<ModuleDeferredBreakpoint> _moduleDeferred = [];
    private readonly List<JitDeferredBreakpoint> _jitDeferred = [];
    private readonly HashSet<ulong> _placedBreakpoints = [];

    private bool HasPending => _moduleDeferred.Count > 0 || _jitDeferred.Count > 0;

    private int PointerSize => memory.PointerSize;

    public void AddMethodBreakpoint(string moduleName, string methodName, uint ilOffset = 0, bool noFutureModule = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleName);
        ArgumentException.ThrowIfNullOrEmpty(methodName);

        bool needNotifications = false;
        if (TryGetDac(out ISOSDacInterface? dac))
        {
            foreach (ClrDataAddress moduleAddr in FindModules(dac, moduleName))
            {
                ResolveModuleDeferredMethod(dac, moduleAddr, moduleName, methodName, ilOffset);
                if (ResolveJitDeferred(dac, moduleAddr))
                {
                    needNotifications = true;
                }
            }
        }

        if (!noFutureModule)
        {
            AddModuleDeferred(new ModuleDeferredMethodBreakpoint(moduleName, methodName, ilOffset));
            needNotifications = true;
        }

        if (needNotifications)
        {
            SyncNotificationRegistration();
            console.WriteLine("Adding pending breakpoints...");
        }
    }

    public void AddSourceLineBreakpoint(string fileName, int lineNumber, bool noFutureModule = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        if (lineNumber <= 0)
        {
            throw new DiagnosticsException("Line number must be positive");
        }

        bool needNotifications = false;
        if (TryGetDac(out ISOSDacInterface? dac) && GetSourceLineService() is not null)
        {
            foreach (ClrDataAddress moduleAddr in FindModules(dac, moduleNameFilter: null))
            {
                if (dac.TryGetClrModule(moduleAddr, out IXCLRDataModule? clrModule) &&
                    ResolveModuleDeferredSourceLine(clrModule, moduleAddr, fileName, lineNumber) &&
                    ResolveJitDeferred(dac, moduleAddr))
                {
                    needNotifications = true;
                }
            }
        }

        if (!noFutureModule)
        {
            AddModuleDeferred(new ModuleDeferredSourceLineBreakpoint(fileName, lineNumber));
            needNotifications = true;
        }

        if (needNotifications)
        {
            SyncNotificationRegistration();
            console.WriteLine("Adding pending breakpoints...");
        }
    }

    public unsafe void AddMethodDescBreakpoint(ulong methodDesc)
    {
        if (!TryGetDac(out ISOSDacInterface? dac))
        {
            throw new DiagnosticsException("Unable to load CLR data process.");
        }

        string formattedMd = FormatDacAddress(methodDesc, PointerSize);
        console.WriteLine($"MethodDesc = {formattedMd}");

        DacpMethodDescData mdData = default;
        ClrDataAddress mdAddr = ToClrDataAddress(methodDesc, PointerSize);
        if (dac.GetMethodDescData(mdAddr, default, &mdData, 0, null, null) != 0)
        {
            console.WriteLine($"{formattedMd} is not a valid MethodDesc");
            return;
        }

        if (mdData.bHasNativeCode != 0)
        {
            PlaceBreakpoint(dac, ToTargetAddress(mdData.NativeCodeAddr, PointerSize));
            return;
        }

        if (mdData.bIsDynamic != 0)
        {
            ulong slotAddr = ToTargetAddress(mdData.AddressOfNativeCodeSlot, PointerSize);
            string formattedSlot = FormatDacAddress(slotAddr, PointerSize);
            if (target.Host.HostType == HostType.DbgEng)
            {
                console.WriteLine($"This DynamicMethodDesc is not yet JITTED. Placing memory breakpoint at {formattedSlot}");
                string width = PointerSize == 8 ? "w8" : "w4";
                target.ExecuteDebuggerCommand($"ba {width} /1 {slotAddr:x} \"bp poi({slotAddr:x}); g\"");
            }
            else
            {
                console.WriteLineError($"This DynamicMethodDesc is not yet JITTED {formattedSlot}");
            }
            return;
        }

        string? methodName = dac.GetMethodName(mdAddr);
        if (string.IsNullOrEmpty(methodName))
        {
            console.WriteLine($"Unable to get method name for MethodDesc {formattedMd}");
            return;
        }

        ClrDataAddress moduleAddr = mdData.ModulePtr;
        string moduleName = dac.GetModuleName(moduleAddr, modules, target.OperatingSystem, PointerSize) ?? dac.GetModuleSimpleName(moduleAddr) ?? string.Empty;

        AddJitDeferred(JitDeferredBreakpoint.ForMethod(moduleName, methodName, moduleAddr, mdData.MDToken, ilOffset: 0));
        ResolveJitDeferred(dac, moduleAddr);
        SyncNotificationRegistration();
        console.WriteLine("Adding pending breakpoints...");
    }

    public void ListBreakpoints()
    {
        string prefix = target.Host.HostType == HostType.DbgEng ? "!" : string.Empty;
        console.WriteLine($"{prefix}bpmd pending breakpoint list");
        console.WriteLine(" Breakpoint index - Location, ModuleID, Method Token");

        string zeroModHex = FormatDacAddress(0, PointerSize);
        int index = 1;
        foreach (ModuleDeferredBreakpoint deferred in _moduleDeferred)
        {
            console.WriteLine($"{index++} - {deferred.FormatListLocation()}, 0x{zeroModHex}, 0x{0:x8}");
        }

        foreach (JitDeferredBreakpoint jitDeferred in _jitDeferred)
        {
            string modHex = FormatDacAddress(jitDeferred.ModuleAddress, PointerSize);
            console.WriteLine($"{index++} - {jitDeferred.DisplayLocation}, 0x{modHex}, 0x{jitDeferred.MethodToken:x8}");
        }
    }

    public void ClearBreakpoint(int oneBasedIndex)
    {
        int zeroBasedIndex = oneBasedIndex - 1;
        if (zeroBasedIndex < 0 || zeroBasedIndex >= _moduleDeferred.Count + _jitDeferred.Count)
        {
            console.WriteLine("Invalid pending breakpoint index.");
            return;
        }

        if (zeroBasedIndex < _moduleDeferred.Count)
        {
            ModuleDeferredBreakpoint deferred = _moduleDeferred[zeroBasedIndex];
            console.WriteLine($"{oneBasedIndex} - {deferred.FormatClearLocation()}, {FormatDacAddress(0, PointerSize)}");
            _moduleDeferred.RemoveAt(zeroBasedIndex);
        }
        else
        {
            int jitDeferredIndex = zeroBasedIndex - _moduleDeferred.Count;
            JitDeferredBreakpoint jitDeferred = _jitDeferred[jitDeferredIndex];
            console.WriteLine($"{oneBasedIndex} - {jitDeferred.ClearLocation}, {FormatDacAddress(jitDeferred.ModuleAddress, PointerSize)}");
            _jitDeferred.RemoveAt(jitDeferredIndex);
        }

        console.WriteLine("Cleared");
        SyncNotificationRegistration();
    }

    public void ClearAllBreakpoints()
    {
        _moduleDeferred.Clear();
        _jitDeferred.Clear();
        _placedBreakpoints.Clear();
        SyncNotificationRegistration();
        console.WriteLine("All pending breakpoints cleared.");
    }

    bool IClrNotificationHandler.OnRuntimeLoaded()
    {
        if (_moduleDeferred.Count == 0 || !TryGetDac(out ISOSDacInterface? dac))
        {
            return false;
        }

        foreach (ClrDataAddress moduleAddr in FindModules(dac, moduleNameFilter: null))
        {
            ResolveModuleDeferred(dac, moduleAddr);
        }

        SyncNotificationRegistration();
        return false;
    }

    bool IClrNotificationHandler.OnModuleLoaded(IXCLRDataModule? module)
    {
        if (module is null || _moduleDeferred.Count == 0 || !TryGetDac(out ISOSDacInterface? dac))
        {
            return false;
        }

        if (module.TryGetModuleAddress(out ClrDataAddress moduleAddr))
        {
            ResolveModuleDeferred(dac, moduleAddr, module);
            SyncNotificationRegistration();
        }

        return false;
    }

    bool IClrNotificationHandler.OnModuleUnloaded(IXCLRDataModule? module)
    {
        if (module is null || _jitDeferred.Count == 0)
        {
            return false;
        }

        if (module.TryGetModuleAddress(out ClrDataAddress moduleAddr))
        {
            _jitDeferred.RemoveAll(jitDeferred => jitDeferred.ModuleAddress == moduleAddr);
            SyncNotificationRegistration();
        }

        return false;
    }

    bool IClrNotificationHandler.OnCodeGenerated(IXCLRDataMethodInstance? method)
    {
        // Only needed for Desktop .NET Framework because its DAC does not support OnCodeGenerated2.
        if (context.GetCurrentRuntime()?.RuntimeType != RuntimeType.Desktop)
        {
            return false;
        }

        HandleCodeGenerated(method, nativeCodeLocation: null);
        return false;
    }

    bool IClrNotificationHandler.OnCodeGenerated2(IXCLRDataMethodInstance? method, ClrDataAddress nativeCodeLocation)
    {
        HandleCodeGenerated(method, ToTargetAddress(nativeCodeLocation, PointerSize));
        return false;
    }

    private unsafe void HandleCodeGenerated(IXCLRDataMethodInstance? method, ulong? nativeCodeLocation)
    {
        if (method is null || _jitDeferred.Count == 0 || !TryGetDac(out ISOSDacInterface? dac))
        {
            return;
        }

        if (!TryGetMethodAndModuleNames(method, out string? methodName, out IXCLRDataModule? module, out string? moduleName))
        {
            return;
        }

        console.WriteLine($"JITTED {moduleName}!{methodName}");
        if (!module.TryGetModuleAddress(out ClrDataAddress moduleAddr))
        {
            console.WriteLine("Failed to request module address.");
            return;
        }

        uint methodToken = 0;
        if (method.GetTokenAndScope(&methodToken, new DacComNullableByRef<IXCLRDataModule>(isNullRef: true)) != 0)
        {
            return;
        }

        foreach (JitDeferredBreakpoint jitDeferred in _jitDeferred)
        {
            if (jitDeferred.ModuleAddress == moduleAddr && jitDeferred.MethodToken == methodToken)
            {
                TryPlaceBreakpointForInstance(dac, method, jitDeferred.ILOffset, nativeCodeLocation);
            }
        }
    }

    private void SyncNotificationRegistration()
    {
        if (!HasPending)
        {
            notifications.RemoveHandler(HandlerName);
            return;
        }

        CLRDataOtherNotifyFlag flags = 0;
        if (_moduleDeferred.Count > 0)
        {
            flags |= CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_LOAD;
        }
        if (_jitDeferred.Count > 0)
        {
            flags |= CLRDataOtherNotifyFlag.CLRDATA_NOTIFY_ON_MODULE_UNLOAD;
        }

        notifications.SetHandler(HandlerName, this, flags);
    }

    private void ResolveModuleDeferred(ISOSDacInterface dac, ClrDataAddress moduleAddr, IXCLRDataModule? clrModule = null)
    {
        if (_moduleDeferred.Count == 0)
        {
            return;
        }

        clrModule ??= dac.TryGetClrModule(moduleAddr, out IXCLRDataModule? m) ? m : null;
        foreach (ModuleDeferredBreakpoint deferred in _moduleDeferred)
        {
            switch (deferred)
            {
                case ModuleDeferredMethodBreakpoint method when ModuleMatchesName(dac, moduleAddr, method.ModuleName):
                    ResolveModuleDeferredMethod(dac, moduleAddr, method.ModuleName, method.MethodName, method.ILOffset);
                    break;
                case ModuleDeferredSourceLineBreakpoint source when clrModule is not null:
                    ResolveModuleDeferredSourceLine(clrModule, moduleAddr, source.FileName, source.LineNumber);
                    break;
            }
        }

        ResolveJitDeferred(dac, moduleAddr);
    }

    private bool ResolveJitDeferred(ISOSDacInterface dac, ClrDataAddress moduleAddr)
    {
        bool needUpdates = false;
        foreach (JitDeferredBreakpoint jitDeferred in _jitDeferred)
        {
            if (jitDeferred.ModuleAddress == moduleAddr && ResolveSpecificBreakpoint(dac, jitDeferred))
            {
                needUpdates = true;
            }
        }

        return needUpdates;
    }

    private unsafe bool ResolveSpecificBreakpoint(ISOSDacInterface dac, JitDeferredBreakpoint entry)
    {
        if (!dac.TryGetClrModule(entry.ModuleAddress, out IXCLRDataModule? clrModule))
        {
            return false;
        }

        DacComNullableByRef<IXCLRDataMethodDefinition> methodRef = new(isNullRef: false);
        if (clrModule.GetMethodDefinitionByToken(entry.MethodToken, methodRef) != 0 || methodRef.Interface is null)
        {
            return false;
        }

        IXCLRDataMethodDefinition methodDef = methodRef.Interface;
        bool foundCode = false;
        foreach (IXCLRDataMethodInstance instance in EnumerateMethodInstances(methodDef))
        {
            if (TryPlaceBreakpointForInstance(dac, instance, entry.ILOffset))
            {
                foundCode = true;
            }
        }

        int isGeneric = 0;
        methodDef.HasClassOrMethodInstantiation(&isGeneric);

        return (!foundCode || isGeneric != 0) && ArmCodeNotification(methodDef);
    }

    private bool ArmCodeNotification(IXCLRDataMethodDefinition methodDef)
    {
        if (methodDef.SetCodeNotification((uint)CLRDataMethodCodeNotification.CLRDATA_METHNOTIFY_GENERATED) != 0)
        {
            console.WriteLine("Failed to set code notification");
            return false;
        }

        return true;
    }

    private static unsafe List<IXCLRDataMethodInstance> EnumerateMethodInstances(IXCLRDataMethodDefinition methodDef)
    {
        List<IXCLRDataMethodInstance> instances = [];
        ulong handle = 0;
        if (methodDef.StartEnumInstances(null, &handle) != 0)
        {
            return instances;
        }

        try
        {
            while (true)
            {
                DacComNullableByRef<IXCLRDataMethodInstance> instRef = new(isNullRef: false);
                if (methodDef.EnumInstance(&handle, instRef) != 0 || instRef.Interface is null)
                {
                    break;
                }

                instances.Add(instRef.Interface);
            }
        }
        finally
        {
            methodDef.EndEnumInstances(handle);
        }

        return instances;
    }

    private unsafe bool TryPlaceBreakpointForInstance(
        ISOSDacInterface dac,
        IXCLRDataMethodInstance inst,
        uint ilOffset,
        ulong? nativeCodeLocation = null)
    {
        if (nativeCodeLocation.HasValue)
        {
            if (ilOffset == 0 || !TryPlaceBreakpointsByILOffset(dac, inst, ilOffset))
            {
                PlaceBreakpoint(dac, nativeCodeLocation.Value);
            }
            return true;
        }

        if (TryPlaceBreakpointsByILOffset(dac, inst, ilOffset))
        {
            return true;
        }

        if (ilOffset == 0)
        {
            ClrDataAddress entryAddr = default;
            if (inst.GetRepresentativeEntryAddress(&entryAddr) == 0)
            {
                PlaceBreakpoint(dac, ToTargetAddress(entryAddr, PointerSize));
                return true;
            }
        }

        return false;
    }

    private unsafe bool TryPlaceBreakpointsByILOffset(ISOSDacInterface dac, IXCLRDataMethodInstance inst, uint ilOffset)
    {
        uint rangesNeeded = 0;
        if (inst.GetAddressRangesByILOffset(ilOffset, 0, &rangesNeeded, null) != 0 || rangesNeeded == 0)
        {
            return false;
        }

        ClrDataAddressRange[] ranges = new ClrDataAddressRange[rangesNeeded];
        if (inst.GetAddressRangesByILOffset(ilOffset, rangesNeeded, null, ranges) != 0)
        {
            return false;
        }

        for (uint i = 0; i < rangesNeeded; i++)
        {
            PlaceBreakpoint(dac, ToTargetAddress(ranges[i].startAddress, PointerSize));
        }

        return true;
    }

    private unsafe void ResolveModuleDeferredMethod(ISOSDacInterface dac, ClrDataAddress moduleAddr, string moduleName, string methodName, uint ilOffset)
    {
        if (!dac.TryGetClrModule(moduleAddr, out IXCLRDataModule? clrModule))
        {
            return;
        }

        ulong handle = 0;
        fixed (char* namePtr = methodName)
        {
            if (clrModule.StartEnumMethodDefinitionsByName(namePtr, 0, &handle) != 0)
            {
                return;
            }
        }

        try
        {
            while (true)
            {
                DacComNullableByRef<IXCLRDataMethodDefinition> methodRef = new(isNullRef: false);
                if (clrModule.EnumMethodDefinitionByName(&handle, methodRef) != 0 || methodRef.Interface is null)
                {
                    break;
                }

                uint token = 0;
                if (methodRef.Interface.GetTokenAndScope(&token, new DacComNullableByRef<IXCLRDataModule>(isNullRef: true)) == 0)
                {
                    AddJitDeferred(JitDeferredBreakpoint.ForMethod(moduleName, methodName, moduleAddr, token, ilOffset));
                }
            }
        }
        finally
        {
            clrModule.EndEnumMethodDefinitionsByName(handle);
        }
    }

    private bool ResolveModuleDeferredSourceLine(IXCLRDataModule clrModule, ClrDataAddress moduleAddr, string fileName, int lineNumber)
    {
        if (GetSourceLineService() is not ManagedSourceLineService sourceLines ||
            !sourceLines.TryResolveSequencePoint(clrModule, fileName, lineNumber, out uint methodToken, out uint ilOffset))
        {
            return false;
        }

        AddJitDeferred(JitDeferredBreakpoint.ForSourceLine(fileName, lineNumber, moduleAddr, methodToken, ilOffset));
        return true;
    }

    private void AddModuleDeferred(ModuleDeferredBreakpoint candidate)
    {
        foreach (ModuleDeferredBreakpoint existing in _moduleDeferred)
        {
            if (existing.IsDuplicateOf(candidate))
            {
                return;
            }
        }

        _moduleDeferred.Insert(0, candidate);
    }

    private void AddJitDeferred(JitDeferredBreakpoint candidate)
    {
        foreach (JitDeferredBreakpoint existing in _jitDeferred)
        {
            if (existing.ModuleAddress == candidate.ModuleAddress &&
                existing.MethodToken == candidate.MethodToken &&
                existing.ILOffset == candidate.ILOffset)
            {
                return;
            }
        }

        _jitDeferred.Insert(0, candidate);
    }

    private unsafe void PlaceBreakpoint(ISOSDacInterface dac, ulong address)
    {
        if (address == 0 || !_placedBreakpoints.Add(address))
        {
            return;
        }

        string methodName = "UNKNOWN";
        ClrDataAddress mdPtr = default;
        if (dac.GetMethodDescPtrFromIP(ToClrDataAddress(address, PointerSize), &mdPtr) == 0)
        {
            methodName = dac.GetMethodName(mdPtr) ?? "UNKNOWN";
        }

        string formattedAddr = FormatDacAddress(address, PointerSize);
        string displayCommand = target.Host.HostType == HostType.DbgEng
            ? $"bp {formattedAddr}"
            : $"breakpoint set --address 0x{formattedAddr}";
        console.WriteLine($"Setting breakpoint: {displayCommand} [{methodName}]");
        target.SetBreakpoint(address);
    }

    private ManagedSourceLineService? GetSourceLineService() =>
        context.GetCurrentRuntime()?.Services.GetService<ManagedSourceLineService>();

    private bool TryGetDac([NotNullWhen(true)] out ISOSDacInterface? dac)
    {
        dac = null;
        if (context.GetCurrentRuntime()?.Services.GetService<RuntimeWrapper>() is not RuntimeWrapper wrapper ||
            wrapper.GetSosDac(out ISOSDacInterface sosDac) != 0 ||
            sosDac is null)
        {
            return false;
        }

        dac = sosDac;
        return true;
    }

    private static unsafe bool TryGetMethodAndModuleNames(
        IXCLRDataMethodInstance method,
        [NotNullWhen(true)] out string? methodName,
        [NotNullWhen(true)] out IXCLRDataModule? module,
        [NotNullWhen(true)] out string? moduleName)
    {
        methodName = ReadDacString((count, buffer, needed) => method.GetName(0, count, needed, buffer));
        if (methodName is null)
        {
            module = null;
            moduleName = null;
            return false;
        }

        DacComNullableByRef<IXCLRDataModule> modRef = new(isNullRef: false);
        if (method.GetTokenAndScope(null, modRef) != 0 || modRef.Interface is null)
        {
            module = null;
            moduleName = null;
            return false;
        }

        module = modRef.Interface;
        IXCLRDataModule resolvedModule = module;
        moduleName = ReadDacString((count, buffer, needed) => resolvedModule.GetName(count, needed, buffer));
        return moduleName is not null;
    }

    private List<ClrDataAddress> FindModules(ISOSDacInterface dac, string? moduleNameFilter)
    {
        List<ClrDataAddress> result = [];
        HashSet<ClrDataAddress> seen = [];

        foreach (ClrDataAddress domainAddr in dac.EnumerateAppDomains())
        {
            foreach (ClrDataAddress assemblyAddr in dac.EnumerateAssemblies(domainAddr))
            {
                foreach (ClrDataAddress moduleAddr in dac.EnumerateModules(domainAddr, assemblyAddr))
                {
                    if (moduleAddr != 0 && seen.Add(moduleAddr) && (moduleNameFilter is null || ModuleMatchesName(dac, moduleAddr, moduleNameFilter)))
                    {
                        result.Add(moduleAddr);
                    }
                }
            }
        }

        return result;
    }

    private bool ModuleMatchesName(ISOSDacInterface dac, ClrDataAddress moduleAddr, string requestedName)
    {
        string? fileName = dac.GetModuleName(moduleAddr, modules, target.OperatingSystem, PointerSize) ?? dac.GetModuleSimpleName(moduleAddr);
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        string leafName = Path.GetFileName(fileName);
        return fileName.Equals(requestedName, StringComparison.OrdinalIgnoreCase) ||
               leafName.Equals(requestedName, StringComparison.OrdinalIgnoreCase) ||
               Path.GetFileNameWithoutExtension(leafName).Equals(requestedName, StringComparison.OrdinalIgnoreCase);
    }

    private abstract record ModuleDeferredBreakpoint
    {
        public abstract string FormatListLocation();
        public abstract string FormatClearLocation();
        public abstract bool IsDuplicateOf(ModuleDeferredBreakpoint other);
    }

    private sealed record ModuleDeferredMethodBreakpoint(string ModuleName, string MethodName, uint ILOffset) : ModuleDeferredBreakpoint
    {
        public override string FormatListLocation() => $"{ModuleName}!{MethodName}+{ILOffset}";
        public override string FormatClearLocation() => $"{ModuleName}, {MethodName}";

        public override bool IsDuplicateOf(ModuleDeferredBreakpoint other) =>
            other is ModuleDeferredMethodBreakpoint u &&
            string.Equals(ModuleName, u.ModuleName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(MethodName, u.MethodName, StringComparison.Ordinal);
    }

    private sealed record ModuleDeferredSourceLineBreakpoint(string FileName, int LineNumber) : ModuleDeferredBreakpoint
    {
        public override string FormatListLocation() => $"{FileName}:{LineNumber}";
        public override string FormatClearLocation() => $"{FileName}, {LineNumber}";

        public override bool IsDuplicateOf(ModuleDeferredBreakpoint other) =>
            other is ModuleDeferredSourceLineBreakpoint u &&
            string.Equals(FileName, u.FileName, StringComparison.OrdinalIgnoreCase) &&
            LineNumber == u.LineNumber;
    }

    private sealed record JitDeferredBreakpoint(
        ClrDataAddress ModuleAddress,
        uint MethodToken,
        uint ILOffset,
        string DisplayLocation,
        string ClearLocation)
    {
        public static JitDeferredBreakpoint ForMethod(string moduleName, string methodName, ClrDataAddress moduleAddress, uint methodToken, uint ilOffset) =>
            new(moduleAddress, methodToken, ilOffset, $"{moduleName}!{methodName}+{ilOffset}", $"{moduleName}, {methodName}");

        public static JitDeferredBreakpoint ForSourceLine(string fileName, int lineNumber, ClrDataAddress moduleAddress, uint methodToken, uint ilOffset) =>
            new(moduleAddress, methodToken, ilOffset, $"{fileName}:{lineNumber}", $"{fileName}, {lineNumber}");
    }
}
