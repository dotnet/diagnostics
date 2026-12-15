// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#include <windows.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include "extensions.h"

// Error output.
#define DEBUG_OUTPUT_ERROR             0x00000002

Extensions* Extensions::s_extensions = nullptr;

/// <summary>
/// Creates a new Extensions instance
/// </summary>
/// <param name="pDebuggerServices">debugger service or nullptr</param>
Extensions::Extensions(ILldbDebuggerServices* pDebuggerServices) :
    m_pDebuggerServices(pDebuggerServices),
    m_pHostServices(nullptr)
{
    if (pDebuggerServices != nullptr)
    {
        pDebuggerServices->AddRef();
    }
}

/// <summary>
/// Cleans up the Extensions instance on debugger exit
/// </summary>
Extensions::~Extensions()
{
    DestroyTarget();
    if (m_pHostServices != nullptr)
    {
        m_pHostServices->Uninitialize();
        m_pHostServices->Release();
        m_pHostServices = nullptr;
    }
    if (m_pDebuggerServices != nullptr)
    {
        m_pDebuggerServices->Release();
        m_pDebuggerServices = nullptr;
    }
    s_extensions = nullptr;
}

/// <summary>
/// Returns the extension service interface or null
/// </summary>
ILldbHostServices* Extensions::GetHostServices()
{
    if (m_pHostServices == nullptr && m_pDebuggerServices != nullptr)
    {
        InitializeHosting(m_pDebuggerServices, &m_pHostServices);
    }
    return m_pHostServices;
}

/// <summary>
/// Updates the target for the given process ID
/// </summary>
HRESULT Extensions::UpdateTarget(ULONG processId)
{
    if (m_pHostServices != nullptr)
    {
        return m_pHostServices->UpdateTarget(processId);
    }
    return S_OK;
}

/// <summary>
/// Flush the target instance
/// </summary>
void Extensions::FlushTarget()
{
    if (m_pHostServices != nullptr)
    {
        m_pHostServices->FlushTarget();
    }
}

/// <summary>
/// Destroy the target instance
/// </summary>
void Extensions::DestroyTarget()
{
    if (m_pHostServices != nullptr)
    {
        m_pHostServices->DestroyTarget();
    }
}

/// <summary>
/// Internal output helper function
/// </summary>
static void InternalOutputVaList(
    ULONG mask,
    PCSTR format,
    va_list args)
{
    ILldbDebuggerServices* debuggerServices = GetDebuggerServices();
    if (debuggerServices == nullptr)
    {
        return;
    }

    char str[1024];
    va_list argsCopy;
    va_copy(argsCopy, args);

    int length = vsnprintf(str, sizeof(str), format, args);
    if (length < 0)
    {
        va_end(argsCopy);
        return;
    }
    if ((size_t)length < sizeof(str))
    {
        debuggerServices->OutputString(mask, str);
    }
    else
    {
        char* str_ptr = (char*)::malloc(length + 1);
        if (str_ptr != nullptr)
        {
            vsnprintf(str_ptr, length + 1, format, argsCopy);
            debuggerServices->OutputString(mask, str_ptr);
            ::free(str_ptr);
        }
    }
    va_end(argsCopy);
}

/// <summary>
/// Internal trace output for extensions library
/// </summary>
void TraceHostingError(PCSTR format, ...)
{
    ILldbDebuggerServices* debuggerServices = GetDebuggerServices();
    if (debuggerServices == nullptr)
    {
        return;
    }
    va_list args;
    va_start(args, format);
    debuggerServices->OutputString(DEBUG_OUTPUT_ERROR, "SOS_HOSTING: ");
    InternalOutputVaList(DEBUG_OUTPUT_ERROR, format, args);
    va_end(args);
}
