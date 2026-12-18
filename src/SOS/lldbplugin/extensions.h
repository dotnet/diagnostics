// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#pragma once

#include <corhdr.h>
#include "lldbhostservices.h"
#include "lldbdebuggerservices.h"

extern HRESULT InitializeHosting(ILldbDebuggerServices* debuggerServices, ILldbHostServices** hostServices);

#ifdef __cplusplus
extern "C" {
#endif

class Extensions
{
protected:
    static Extensions* s_extensions;

    ILldbDebuggerServices* m_pDebuggerServices;
    ILldbHostServices* m_pHostServices;

public:
    Extensions(ILldbDebuggerServices* pDebuggerServices);
    virtual ~Extensions();

    /// <summary>
    /// Return the singleton extensions instance
    /// </summary>
    static Extensions* GetInstance()
    {
        return s_extensions;
    }

    /// <summary>
    /// Returns the debugger services instance
    /// </summary>
    ILldbDebuggerServices* GetDebuggerServices()
    {
        return m_pDebuggerServices;
    }

    /// <summary>
    /// Returns the extension service interface or null
    /// </summary>
    ILldbHostServices* GetHostServices();

    /// <summary>
    /// Creates and/or destroys the target based on the processId.
    /// </summary>
    /// <param name="processId">process id or 0 if none</param>
    /// <returns>error result</returns>
    HRESULT UpdateTarget(ULONG processId);

    /// <summary>
    /// Destroy the target
    /// </summary>
    void DestroyTarget();

    /// <summary>
    /// Flush the target
    /// </summary>
    void FlushTarget();
};

inline ILldbDebuggerServices* GetDebuggerServices()
{
    return Extensions::GetInstance()->GetDebuggerServices();
}

inline ILldbHostServices* GetHostServices()
{
    return Extensions::GetInstance()->GetHostServices();
}

#ifdef __cplusplus
}
#endif
