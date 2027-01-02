// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#pragma once

#include <lldb/API/LLDB.h>
#include "mstypes.h"
#define DEFINE_EXCEPTION_RECORD
#include "lldbdebuggerservices.h"
#include "extensions.h"
#include "dbgtargetcontext.h"
#include "specialdiaginfo.h"
#include "specialthreadinfo.h"
#include "services.h"

extern char *g_coreclrDirectory;
extern LldbDebuggerServices* g_services;

bool 
sosCommandInitialize(lldb::SBDebugger debugger);

bool
setsostidCommandInitialize(lldb::SBDebugger debugger);

//-----------------------------------------------------------------------------------------
// Extension helper class
//-----------------------------------------------------------------------------------------
class PluginExtensions : public Extensions
{
    PluginExtensions(ILldbDebuggerServices* debuggerServices) :
        Extensions(debuggerServices)
    {
    }

public:
    static void Initialize()
    {
        if (s_extensions == nullptr)
        {
            s_extensions = new PluginExtensions(g_services);
        }
    }

    static bool Uninitialize(void* baton, const char** argv)
    {
        if (s_extensions != nullptr)
        {
            s_extensions->DestroyTarget();
        }
        return false;
    }
};
