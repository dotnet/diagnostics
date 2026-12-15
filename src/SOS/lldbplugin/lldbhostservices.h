// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#pragma once

#include <unknwn.h>

#ifdef __cplusplus
extern "C" {
#endif

/// <summary>
/// ILldbHostServices
///
/// The interface that the managed extension infrastructure (SOS.Extensions) provides to the
/// native LLDB plugin (libsosplugin) for target lifecycle and command dispatch.
/// </summary>
MIDL_INTERFACE("27B2CB8D-BDEE-4CBD-B6EF-75880D76D46F")
ILldbHostServices : public IUnknown
{
public:
    /// <summary>
    /// Creates and/or destroys the target based on the processId.
    /// </summary>
    /// <param name="processId">process id or 0 if none</param>
    /// <returns>error result</returns>
    virtual HRESULT STDMETHODCALLTYPE UpdateTarget(
        ULONG processId) = 0;

    /// <summary>
    /// Flush the target instance
    /// </summary>
    virtual void STDMETHODCALLTYPE FlushTarget() = 0;

    /// <summary>
    /// Destroy the target instance
    /// </summary>
    virtual void STDMETHODCALLTYPE DestroyTarget() = 0;

    /// <summary>
    /// Dispatch a managed SOS command
    /// </summary>
    /// <param name="commandName">command name</param>
    /// <param name="commandArguments">command arguments</param>
    /// <returns>error result</returns>
    virtual HRESULT STDMETHODCALLTYPE DispatchCommand(
        PCSTR commandName,
        PCSTR commandArguments) = 0;

    /// <summary>
    /// Uninitialize the extension host services
    /// </summary>
    virtual void STDMETHODCALLTYPE Uninitialize() = 0;
};

#ifdef __cplusplus
};
#endif
