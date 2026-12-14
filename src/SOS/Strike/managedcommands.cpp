// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#include "exts.h"
#include "symbols.h"

// Windows host only managed command stubs

HRESULT ExecuteManagedOnlyCommand(PCSTR commandName, PCSTR args)
{
    IHostServices* hostServices = GetHostServices();
    if (hostServices != nullptr)
    {
        return hostServices->DispatchCommand(commandName, args, /* displayCommandNotFound */ true);
    }
    ExtErr("Unrecognized command '%s' because NativeAOT extension initialization failed.\n", commandName);
    return E_NOTIMPL;
}

DECLARE_API(DumpStackObjects)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("dumpstackobjects", args);
}

DECLARE_API(ClrStack)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("clrstack", args);
}

DECLARE_API(DumpStack)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpstack", args);
}

DECLARE_API(EEStack)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("eestack", args);
}

DECLARE_API(enummem)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("enummem", args);
}

DECLARE_API(GCInfo)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("gcinfo", args);
}

DECLARE_API(u)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("clru", args);
}

#ifndef FEATURE_PAL
DECLARE_API(WatsonBuckets)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("watsonbuckets", args);
}
#endif // !FEATURE_PAL

DECLARE_API(clrma)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("clrma", args);
}

DECLARE_API(clrmaconfig)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("clrmaconfig", args);
}

HRESULT CLRMACreateInstance(void** ppCLRMA)
{
    return (Extensions::GetInstance() != nullptr && GetHostServices() != nullptr) ? NativeAotClrmaCreateInstance(ppCLRMA) : E_NOTIMPL;
}

HRESULT CLRMAReleaseInstance()
{
    return NativeAotClrmaReleaseInstance();
}

DECLARE_API(Threads)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("clrthreads", args);
}

#ifdef FEATURE_COMINTEROP
DECLARE_API(COMState)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("comstate", args);
}

DECLARE_API(DumpRCW)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumprcw", args);
}

DECLARE_API(DumpCCW)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpccw", args);
}

DECLARE_API(RCWCleanupList)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("rcwcleanuplist", args);
}
#endif // FEATURE_COMINTEROP

DECLARE_API(PrintException)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("printexception", args);
}

DECLARE_API(EEHeap)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("eeheap", args);
}

DECLARE_API(TraverseHeap)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("traverseheap", args);
}

DECLARE_API(DumpRuntimeTypes)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("dumpruntimetypes", args);
}

DECLARE_API(DumpHeap)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("dumpheap", args);
}

DECLARE_API(VerifyHeap)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("verifyheap", args);
}

DECLARE_API(AnalyzeOOM)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("analyzeoom", args);
}

DECLARE_API(VerifyObj)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("verifyobj", args);
}

DECLARE_API(ListNearObj)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("listnearobj", args);
}

DECLARE_API(GCHeapStat)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("gcheapstat", args);
}

DECLARE_API(FinalizeQueue)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("finalizequeue", args);
}

DECLARE_API(ThreadPool)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("threadpool", args);
}

DECLARE_API(PathTo)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("pathto", args);
}

DECLARE_API(GCRoot)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("gcroot", args);
}

DECLARE_API(GCWhere)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("gcwhere", args);
}

DECLARE_API(Name2EE)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("name2ee", args);
}

DECLARE_API(Token2EE)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("token2ee", args);
}

DECLARE_API(ObjSize)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("objsize", args);
}

DECLARE_API(SetSymbolServer)
{
    INIT_API_EXT();

    // Clear negative symbol lookup cache so modules are retried with the new configuration.
    ClearSymbolLookupCache();

    return ExecuteManagedOnlyCommand("setsymbolserver", args);
}

DECLARE_API(assemblies)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("assemblies", args);
}

DECLARE_API(crashinfo)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("crashinfo", args);
}

DECLARE_API(DumpAsync)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpasync", args);
}

DECLARE_API(DumpAssembly)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpassembly", args);
}

DECLARE_API(DumpDomain)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpdomain", args);
}

DECLARE_API(DumpModule)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpmodule", args);
}

DECLARE_API(SaveModule)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("savemodule", args);
}

DECLARE_API(SaveAllModules)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("saveallmodules", args);
}

DECLARE_API(DumpObj)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpobj", args);
}

DECLARE_API(DumpALC)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpalc", args);
}

DECLARE_API(DumpArray)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumparray", args);
}

DECLARE_API(DumpClass)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpclass", args);
}

DECLARE_API(DumpDelegate)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpdelegate", args);
}

DECLARE_API(DumpMT)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpmt", args);
}

DECLARE_API(DumpMD)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpmd", args);
}

DECLARE_API(IP2MD)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("ip2md", args);
}

DECLARE_API(EHInfo)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("ehinfo", args);
}

DECLARE_API(GCHandles)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("gchandles", args);
}

DECLARE_API(FindAppDomain)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("findappdomain", args);
}

DECLARE_API(EEVersion)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("eeversion", args);
}

DECLARE_API(DumpSigElem)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpsigelem", args);
}

DECLARE_API(DumpSig)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpsig", args);
}

DECLARE_API(DumpIL)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpil", args);
}

DECLARE_API(DumpVC)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpvc", args);
}

DECLARE_API(ThreadState)
{
    INIT_API_NODAC();
    return ExecuteManagedOnlyCommand("threadstate", args);
}

DECLARE_API(DumpGCData)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpgcdata", args);
}

DECLARE_API(SyncBlk)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("syncblk", args);
}

DECLARE_API(logging)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("logging", args);
}

DECLARE_API(maddress)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("maddress", args);
}

DECLARE_API(dumpexceptions)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpexceptions", args);
}

DECLARE_API(dumpgen)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumpgen", args);
}

DECLARE_API(sizestats)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("sizestats", args);
}

DECLARE_API(DumpHttp)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumphttp", args);
}

DECLARE_API(DumpRequests)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumprequests", args);
}

DECLARE_API(dumplocks)
{
    INIT_API_EXT();
    return ExecuteManagedOnlyCommand("dumplocks", args);
}

DECLARE_API(DumpLog)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("dumplog", args);
}

DECLARE_API(HistInit)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("histinit", args);
}

DECLARE_API(HistClear)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("histclear", args);
}

DECLARE_API(HistObj)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("histobj", args);
}

DECLARE_API(HistObjFind)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("histobjfind", args);
}

DECLARE_API(HistRoot)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("histroot", args);
}

DECLARE_API(HistStats)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("histstats", args);
}

DECLARE_API(GCHandleLeaks)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("gchandleleaks", args);
}

DECLARE_API(StopOnCatch)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("stoponcatch", args);
}

DECLARE_API(FindRoots)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("findroots", args);
}

DECLARE_API(bpmd)
{
    INIT_API_EXT();
    MINIDUMP_NOT_SUPPORTED();
    return ExecuteManagedOnlyCommand("bpmd", args);
}

typedef HRESULT (*PFN_COMMAND)(PDEBUG_CLIENT client, PCSTR args);

//
// Executes managed extension commands (i.e. !sos)
//
DECLARE_API(ext)
{
    INIT_API_EXT();

    if (args == nullptr || strlen(args) <= 0)
    {
        args = "Help";
    }
    std::string arguments(args);
    size_t pos = arguments.find(' ');
    std::string commandName = arguments.substr(0, pos);
    if (pos != std::string::npos)
    {
        arguments = arguments.substr(pos + 1);
    }
    else
    {
        arguments.clear();
    }
    Status = ExecuteCommand(commandName.c_str(), arguments.c_str());
    if (Status == E_NOTIMPL)
    {
        PFN_COMMAND commandFunc = (PFN_COMMAND)GetProcAddress(g_hInstance, commandName.c_str());
        if (commandFunc != nullptr)
        {
            Status = (*commandFunc)(client, arguments.c_str());
        }
        else 
        {
            ExtErr("Unrecognized command '%s'\n", commandName.c_str());
        }
    }
    return Status;
}

