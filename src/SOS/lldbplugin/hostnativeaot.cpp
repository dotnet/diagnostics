// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#include <windows.h>
#include <dlfcn.h>
#include <errno.h>
#include <string>
#include "extensions.h"

extern void TraceHostingError(PCSTR format, ...);

typedef HRESULT (*SOSInitializeDelegate)(PCSTR sosNativePath, IUnknown* debuggerServices, ILldbHostServices** hostServices);

static SOSInitializeDelegate g_sosInitializeFunc = nullptr;

static HRESULT LoadNativeAotExtensions(std::string& sosModulePath)
{
    Dl_info info;
    if (dladdr((PVOID)&LoadNativeAotExtensions, &info) == 0)
    {
        TraceHostingError("Failed to get SOS module path with dladdr()\n");
        return E_FAIL;
    }
    sosModulePath = info.dli_fname;

    size_t lastSlash = sosModulePath.rfind('/');
    if (lastSlash == std::string::npos)
    {
        TraceHostingError("Failed to parse SOS module path\n");
        return E_FAIL;
    }

    std::string extensionsPath = sosModulePath.substr(0, lastSlash + 1);
#ifdef HOST_OSX
    extensionsPath.append("libsos.dylib");

    // Apple LLDB guards its Mach exception ports; the NativeAOT runtime must not replace them.
    if (setenv("PAL_MachExceptionMode", "7", 0) != 0)
    {
        TraceHostingError("Failed to set PAL_MachExceptionMode: %s\n", strerror(errno));
        return E_FAIL;
    }
#else
    extensionsPath.append("libsos.so");
#endif

    void* extensionsLibrary = dlopen(extensionsPath.c_str(), RTLD_NOW | RTLD_LOCAL);
    if (extensionsLibrary == nullptr)
    {
        TraceHostingError("Failed to load NativeAOT extensions module %s: %s\n", extensionsPath.c_str(), dlerror());
        return E_FAIL;
    }

    g_sosInitializeFunc = reinterpret_cast<SOSInitializeDelegate>(dlsym(extensionsLibrary, "SOSInitialize"));
    if (g_sosInitializeFunc == nullptr)
    {
        TraceHostingError("SOSInitialize export not found in %s\n", extensionsPath.c_str());
        return E_NOINTERFACE;
    }
    return S_OK;
}

HRESULT InitializeHosting(ILldbDebuggerServices* debuggerServices, ILldbHostServices** hostServices)
{
    std::string sosModulePath;
    HRESULT hr = LoadNativeAotExtensions(sosModulePath);
    if (FAILED(hr))
    {
        return hr;
    }

    hr = g_sosInitializeFunc(sosModulePath.c_str(), debuggerServices, hostServices);
    if (FAILED(hr))
    {
        TraceHostingError("NativeAOT extension host initialization failed %08x\n", hr);
        return hr;
    }

    return S_OK;
}
