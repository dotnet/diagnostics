// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("3d6f5f62-7538-11d3-8d5b-00104b35e7ef")]
    public unsafe partial interface ICorDebugController
    {
        [PreserveSig]
        int Stop(uint dwTimeoutIgnored);

        [PreserveSig]
        int Continue(int fIsOutOfBand);

        [PreserveSig]
        int IsRunning(out int pbRunning);

        [PreserveSig]
        int HasQueuedCallbacks(ICorDebugThread pThread, out int pbQueued);

        [PreserveSig]
        int EnumerateThreads(out nint ppThreads);

        [PreserveSig]
        int SetAllThreadsDebugState(CorDebugThreadState state, ICorDebugThread pExceptThisThread);

        [PreserveSig]
        int Detach();

        [PreserveSig]
        int Terminate(uint exitCode);

        [PreserveSig]
        int CanCommitChanges(uint cSnapshots, nint* pSnapshots, out nint pError);

        [PreserveSig]
        int CommitChanges(uint cSnapshots, nint* pSnapshots, out nint pError);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("3d6f5f64-7538-11d3-8d5b-00104b35e7ef")]
    public unsafe partial interface ICorDebugProcess : ICorDebugController
    {
        [PreserveSig]
        int GetID(out uint pdwProcessId);

        [PreserveSig]
        int GetHandle(out nint phProcessHandle);

        [PreserveSig]
        int GetThread(uint dwThreadId, out ICorDebugThread ppThread);

        [PreserveSig]
        int EnumerateObjects(out nint ppObjects);

        [PreserveSig]
        int IsTransitionStub(ulong address, out int pbTransitionStub);

        [PreserveSig]
        int IsOSSuspended(uint threadID, out int pbSuspended);

        [PreserveSig]
        int GetThreadContext(uint threadID, uint contextSize, byte* context);

        [PreserveSig]
        int SetThreadContext(uint threadID, uint contextSize, byte* context);

        [PreserveSig]
        int ReadMemory(ulong address, uint size, byte* buffer, out nuint read);

        [PreserveSig]
        int WriteMemory(ulong address, uint size, byte* buffer, out nuint written);

        [PreserveSig]
        int ClearCurrentException(uint threadID);

        [PreserveSig]
        int EnableLogMessages(int fOnOff);

        [PreserveSig]
        int ModifyLogSwitch(char* pLogSwitchName, int lLevel);

        [PreserveSig]
        int EnumerateAppDomains(out ICorDebugAppDomainEnum ppAppDomains);

        [PreserveSig]
        int GetObject(out ICorDebugValue ppObject);

        [PreserveSig]
        int ThreadForFiberCookie(uint fiberCookie, out ICorDebugThread ppThread);

        [PreserveSig]
        int GetHelperThreadID(out uint pThreadID);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("3d6f5f63-7538-11d3-8d5b-00104b35e7ef")]
    public unsafe partial interface ICorDebugAppDomain : ICorDebugController
    {
        [PreserveSig]
        int GetProcess(out ICorDebugProcess ppProcess);

        [PreserveSig]
        int EnumerateAssemblies(out ICorDebugAssemblyEnum ppAssemblies);

        [PreserveSig]
        int GetModuleFromMetaDataInterface(nint pIMetaData, out ICorDebugModule ppModule);

        [PreserveSig]
        int EnumerateBreakpoints(out nint ppBreakpoints);

        [PreserveSig]
        int EnumerateSteppers(out nint ppSteppers);

        [PreserveSig]
        int IsAttached(out int pbAttached);

        [PreserveSig]
        int GetName(uint cchName, out uint pcchName, char* szName);

        [PreserveSig]
        int GetObject(out ICorDebugValue ppObject);

        [PreserveSig]
        int Attach();

        [PreserveSig]
        int GetID(out uint pId);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("df59507c-d47a-459e-bce2-6427eac8fd06")]
    public unsafe partial interface ICorDebugAssembly
    {
        [PreserveSig]
        int GetProcess(out ICorDebugProcess ppProcess);

        [PreserveSig]
        int GetAppDomain(out ICorDebugAppDomain ppAppDomain);

        [PreserveSig]
        int EnumerateModules(out ICorDebugModuleEnum ppModules);

        [PreserveSig]
        int GetCodeBase(uint cchName, out uint pcchName, char* szName);

        [PreserveSig]
        int GetName(uint cchName, out uint pcchName, char* szName);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("dba2d8c1-e5c5-4069-8c13-10a7c6abf43d")]
    public unsafe partial interface ICorDebugModule
    {
        [PreserveSig]
        int GetProcess(out ICorDebugProcess ppProcess);

        [PreserveSig]
        int GetBaseAddress(out ulong pAddress);

        [PreserveSig]
        int GetAssembly(out ICorDebugAssembly ppAssembly);

        [PreserveSig]
        int GetName(uint cchName, out uint pcchName, char* szName);

        [PreserveSig]
        int EnableJITDebugging(int bTrackJITInfo, int bAllowJitOpts);

        [PreserveSig]
        int EnableClassLoadCallbacks(int bClassLoadCallbacks);

        [PreserveSig]
        int GetFunctionFromToken(uint methodDef, out ICorDebugFunction ppFunction);

        [PreserveSig]
        int GetFunctionFromRVA(ulong rva, out ICorDebugFunction ppFunction);

        [PreserveSig]
        int GetClassFromToken(uint typeDef, out ICorDebugClass ppClass);

        [PreserveSig]
        int CreateBreakpoint(out nint ppBreakpoint);

        [PreserveSig]
        int GetEditAndContinueSnapshot(out nint ppEditAndContinueSnapshot);

        [PreserveSig]
        int GetMetaDataInterface(in Guid riid, out nint ppObj);

        [PreserveSig]
        int GetToken(out uint pToken);

        [PreserveSig]
        int IsDynamic(out int pDynamic);

        [PreserveSig]
        int GetGlobalVariableValue(uint fieldDef, out ICorDebugValue ppValue);

        [PreserveSig]
        int GetSize(out uint pcBytes);

        [PreserveSig]
        int IsInMemory(out int pInMemory);
    }
}
