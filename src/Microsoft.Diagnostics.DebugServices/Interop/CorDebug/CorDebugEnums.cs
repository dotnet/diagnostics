// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;

namespace Microsoft.Diagnostics.DebugServices.Interop.CorDebug
{
    public enum CorDebugThreadState : int
    {
        THREAD_RUN = 0,
        THREAD_SUSPEND = 1,
    }

    [Flags]
    public enum CorDebugUserState : int
    {
        USER_STOP_REQUESTED = 0x01,
        USER_SUSPEND_REQUESTED = 0x02,
        USER_BACKGROUND = 0x04,
        USER_UNSTARTED = 0x08,
        USER_STOPPED = 0x10,
        USER_WAIT_SLEEP_JOIN = 0x20,
        USER_SUSPENDED = 0x40,
        USER_UNSAFE_POINT = 0x80,
        USER_THREADPOOL = 0x100,
    }

    public enum CorDebugSetContextFlag : int
    {
        SET_CONTEXT_FLAG_ACTIVE_FRAME = 0x1,
        SET_CONTEXT_FLAG_UNWIND_FRAME = 0x2,
    }

    public enum CorDebugInternalFrameType : int
    {
        STUBFRAME_NONE = 0x00000000,
        STUBFRAME_M2U = 0x00000001,
        STUBFRAME_U2M = 0x00000002,
        STUBFRAME_APPDOMAIN_TRANSITION = 0x00000003,
        STUBFRAME_LIGHTWEIGHT_FUNCTION = 0x00000004,
        STUBFRAME_FUNC_EVAL = 0x00000005,
        STUBFRAME_INTERNALCALL = 0x00000006,
        STUBFRAME_CLASS_INIT = 0x00000007,
        STUBFRAME_EXCEPTION = 0x00000008,
        STUBFRAME_SECURITY = 0x00000009,
        STUBFRAME_JIT_COMPILATION = 0x0000000a,
    }

    [Flags]
    public enum CorDebugMappingResult : int
    {
        MAPPING_PROLOG = 0x1,
        MAPPING_EPILOG = 0x2,
        MAPPING_NO_INFO = 0x4,
        MAPPING_UNMAPPED_ADDRESS = 0x8,
        MAPPING_EXACT = 0x10,
        MAPPING_APPROXIMATE = 0x20,
    }
}
