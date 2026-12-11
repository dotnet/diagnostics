// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#pragma once

#include <unknwn.h>

MIDL_INTERFACE("7b52c66b-b09d-45d0-b871-9c113db3c088")
IDebuggerDumpService : public IUnknown
{
public:
    // Returns S_OK when the current target is a minidump without full memory and minidump safe mode is enabled.
    virtual HRESULT STDMETHODCALLTYPE IsMinidumpSafeModeEnabled() = 0;

    // Returns S_OK when the current target is a minidump without full memory.
    virtual HRESULT STDMETHODCALLTYPE IsMinidump() = 0;

    // Returns S_OK when the current target is a kernel-mode debugging session.
    virtual HRESULT STDMETHODCALLTYPE IsKernelMode() = 0;
};
