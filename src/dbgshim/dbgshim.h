// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//*****************************************************************************
// DbgShim.h
//
//*****************************************************************************

#ifndef _DBG_SHIM_H_
#define _DBG_SHIM_H_

#include <windows.h>
#include "metahost.h"

typedef VOID (*PSTARTUP_CALLBACK)(IUnknown *pCordb, PVOID parameter, HRESULT hr);

// Selects how dbgshim locates the data-access layer (DAC/cDAC) for a target.
// For the live-debugging paths (RegisterForRuntimeStartup* and CreateDebuggingInterfaceFromVersion*),
// cDAC is additionally gated by the DOTNET_CDAC_LIVE_DEBUGGING=1 env var. Without it, the cDAC
// attempt is skipped and the legacy DAC is used regardless of this policy.
enum CDacLoadPolicy
{
    // Prefer the debugging tool bundled cDAC, falling back to the legacy DAC. This is the default.
    CDacLoadPolicy_PreferCDac = 0,
    // Use only the cDAC.
    CDacLoadPolicy_CDacOnly = 1,
    // Use only the legacy DAC.
    CDacLoadPolicy_LegacyDacOnly = 2,
};

// cDAC-specific failure HRESULTs. Values mirror CdacHResults in the cDAC
// (Microsoft.Diagnostics.DataContractReader.Abstractions/CdacHResults.cs).

// No usable cDAC contract descriptor could be located for the target runtime module. fdk
#define CDAC_E_DESCRIPTOR_NOT_FOUND ((HRESULT)0xA0DAC011L)

EXTERN_C HRESULT
CreateProcessForLaunch(
    _In_ LPWSTR lpCommandLine,
    _In_ BOOL bSuspendProcess,
    _In_ LPVOID lpEnvironment,
    _In_ LPCWSTR lpCurrentDirectory,
    _Out_ PDWORD pProcessId,
    _Out_ HANDLE *pResumeHandle);

EXTERN_C HRESULT
ResumeProcess(
    _In_ HANDLE hResumeHandle);

EXTERN_C HRESULT
CloseResumeHandle(
    _In_ HANDLE hResumeHandle);

EXTERN_C HRESULT
RegisterForRuntimeStartup(
    _In_ DWORD dwProcessId,
    _In_ PSTARTUP_CALLBACK pfnCallback,
    _In_ PVOID parameter,
    _Out_ PVOID *ppUnregisterToken);

EXTERN_C HRESULT
RegisterForRuntimeStartupEx(
    _In_ DWORD dwProcessId,
    _In_ LPCWSTR szApplicationGroupId,
    _In_ PSTARTUP_CALLBACK pfnCallback,
    _In_ PVOID parameter,
    _Out_ PVOID *ppUnregisterToken);

EXTERN_C HRESULT
RegisterForRuntimeStartup3(
    _In_ DWORD dwProcessId,
    _In_ LPCWSTR szApplicationGroupId,
    _In_ ICLRDebuggingLibraryProvider3* pLibraryProvider,
    _In_ PSTARTUP_CALLBACK pfnCallback,
    _In_ PVOID parameter,
    _Out_ PVOID *ppUnregisterToken);

EXTERN_C HRESULT
UnregisterForRuntimeStartup(
    _In_ PVOID pUnregisterToken);

EXTERN_C HRESULT
GetStartupNotificationEvent(
    _In_ DWORD debuggeePID,
    _Out_ HANDLE* phStartupEvent);

EXTERN_C HRESULT
EnumerateCLRs(DWORD debuggeePID,
    _Out_ HANDLE** ppHandleArrayOut,
    _Out_ LPWSTR** ppStringArrayOut,
    _Out_ DWORD* pdwArrayLengthOut);

EXTERN_C HRESULT
CloseCLREnumeration(
    _In_ HANDLE* pHandleArray,
    _In_ LPWSTR* pStringArray,
    _In_ DWORD dwArrayLength);

EXTERN_C HRESULT
CreateVersionStringFromModule(
    _In_ DWORD pidDebuggee,
    _In_ LPCWSTR szModuleName,
    _Out_writes_to_opt_(cchBuffer, *pdwLength) LPWSTR pBuffer,
    _In_ DWORD cchBuffer,
    _Out_ DWORD* pdwLength);

EXTERN_C HRESULT
CreateDebuggingInterfaceFromVersion(
    _In_ LPCWSTR szDebuggeeVersion,
    _Out_ IUnknown ** ppCordb);

EXTERN_C HRESULT
CreateDebuggingInterfaceFromVersionEx(
    _In_ int iDebuggerVersion,
    _In_ LPCWSTR szDebuggeeVersion,
    _Out_ IUnknown ** ppCordb);

EXTERN_C HRESULT
CreateDebuggingInterfaceFromVersion2(
    _In_ int iDebuggerVersion,
    _In_ LPCWSTR szDebuggeeVersion,
    _In_ LPCWSTR szApplicationGroupId,
    _Out_ IUnknown ** ppCordb);

EXTERN_C HRESULT
CreateDebuggingInterfaceFromVersion3(
    _In_ int iDebuggerVersion,
    _In_ LPCWSTR szDebuggeeVersion,
    _In_ LPCWSTR szApplicationGroupId,
    _In_ ICLRDebuggingLibraryProvider3* pLibraryProvider,
    _Out_ IUnknown ** ppCordb);

EXTERN_C HRESULT
RegisterForRuntimeStartupRemotePort(
    _In_ LPCWSTR szIp,
    _In_ DWORD dwPort,
    _In_ LPCWSTR szPlatform,
    _In_ BOOL bIsServer,
    _In_ LPCWSTR szMscordbiPath,
    _In_ LPCWSTR szAssemblyBasePath,
    _Out_ IUnknown ** ppCordb);

EXTERN_C HRESULT
SetCDacLoadPolicy(
    _In_ CDacLoadPolicy policy);

#endif // _DBG_SHIM_H_
