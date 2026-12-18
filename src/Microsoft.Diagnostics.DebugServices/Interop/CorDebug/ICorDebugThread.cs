// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug
{
    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("938c6d66-7fb6-4f69-b389-425b8987329b")]
    public partial interface ICorDebugThread
    {
        [PreserveSig]
        int GetProcess(out ICorDebugProcess ppProcess);

        [PreserveSig]
        int GetID(out uint pdwThreadId);

        [PreserveSig]
        int GetHandle(out nint phThreadHandle);

        [PreserveSig]
        int GetAppDomain(out ICorDebugAppDomain ppAppDomain);

        [PreserveSig]
        int SetDebugState(CorDebugThreadState state);

        [PreserveSig]
        int GetDebugState(out CorDebugThreadState pState);

        [PreserveSig]
        int GetUserState(out CorDebugUserState pState);

        [PreserveSig]
        int GetCurrentException(out ICorDebugValue ppExceptionObject);

        [PreserveSig]
        int ClearCurrentException();

        [PreserveSig]
        int CreateStepper(out nint ppStepper);

        [PreserveSig]
        int EnumerateChains(out nint ppChains);

        [PreserveSig]
        int GetActiveChain(out nint ppChain);

        [PreserveSig]
        int GetActiveFrame(out ICorDebugFrame ppFrame);

        [PreserveSig]
        int GetRegisterSet(out nint ppRegisters);

        [PreserveSig]
        int CreateEval(out nint ppEval);

        [PreserveSig]
        int GetObject(out ICorDebugValue ppObject);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("F8544EC3-5E4E-46c7-8D3E-A52B8405B1F5")]
    public unsafe partial interface ICorDebugThread3
    {
        [PreserveSig]
        int CreateStackWalk(out ICorDebugStackWalk ppStackWalk);

        [PreserveSig]
        int GetActiveInternalFrames(uint cInternalFrames, out uint pcInternalFrames, nint* ppInternalFrames);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("A0647DE9-55DE-4816-929C-385271C64CF7")]
    public unsafe partial interface ICorDebugStackWalk
    {
        [PreserveSig]
        int GetContext(uint contextFlags, uint contextBufSize, out uint contextSize, byte* contextBuf);

        [PreserveSig]
        int SetContext(CorDebugSetContextFlag flag, uint contextSize, byte* context);

        [PreserveSig]
        int Next();

        [PreserveSig]
        int GetFrame(out ICorDebugFrame pFrame);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("CC7BCAEF-8A68-11d2-983C-0000F808342D")]
    public partial interface ICorDebugFrame
    {
        [PreserveSig]
        int GetChain(out nint ppChain);

        [PreserveSig]
        int GetCode(out nint ppCode);

        [PreserveSig]
        int GetFunction(out ICorDebugFunction ppFunction);

        [PreserveSig]
        int GetFunctionToken(out uint pToken);

        [PreserveSig]
        int GetStackRange(out ulong pStart, out ulong pEnd);

        [PreserveSig]
        int GetCaller(out ICorDebugFrame ppFrame);

        [PreserveSig]
        int GetCallee(out ICorDebugFrame ppFrame);

        [PreserveSig]
        int CreateStepper(out nint ppStepper);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("03E26311-4F76-11d3-88C6-006097945418")]
    public partial interface ICorDebugILFrame : ICorDebugFrame
    {
        [PreserveSig]
        int GetIP(out uint pnOffset, out CorDebugMappingResult pMappingResult);

        [PreserveSig]
        int SetIP(uint nOffset);

        [PreserveSig]
        int EnumerateLocalVariables(out ICorDebugValueEnum ppValueEnum);

        [PreserveSig]
        int GetLocalVariable(uint dwIndex, out ICorDebugValue ppValue);

        [PreserveSig]
        int EnumerateArguments(out ICorDebugValueEnum ppValueEnum);

        [PreserveSig]
        int GetArgument(uint dwIndex, out ICorDebugValue ppValue);

        [PreserveSig]
        int GetStackDepth(out uint pDepth);

        [PreserveSig]
        int GetStackValue(uint dwIndex, out ICorDebugValue ppValue);

        [PreserveSig]
        int CanSetIP(uint nOffset);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("B92CC7F7-9D2D-45c4-BC2B-621FCC9DFBF4")]
    public partial interface ICorDebugInternalFrame : ICorDebugFrame
    {
        [PreserveSig]
        int GetFrameType(out CorDebugInternalFrameType pType);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("C0815BDC-CFAB-447e-A779-C116B454EB5B")]
    public partial interface ICorDebugInternalFrame2
    {
        [PreserveSig]
        int GetAddress(out ulong pAddress);

        [PreserveSig]
        int IsCloserToLeaf(ICorDebugFrame pFrameToCompare, out int pIsCloser);
    }

    [GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
    [Guid("879CAC0A-4A53-4668-B8E3-CB8473CB187F")]
    public partial interface ICorDebugRuntimeUnwindableFrame : ICorDebugFrame
    {
    }
}
