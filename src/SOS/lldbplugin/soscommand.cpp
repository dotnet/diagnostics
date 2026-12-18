// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#include "sosplugin.h"
#include <string.h>

class sosCommand : public lldb::SBCommandPluginInterface
{
public:
    virtual bool
    DoExecute (lldb::SBDebugger debugger,
               char** arguments,
               lldb::SBCommandReturnObject &result)
    {
        LldbDebuggerServices::CurrentResultScope resultScope(g_services, &result);
        result.SetStatus(lldb::eReturnStatusSuccessFinishResult);

        const char* command;
        if (arguments == nullptr || *arguments == nullptr)
        {
            command = "help";
        }
        else
        {
            command = *arguments++;
        }

        if (!g_services->ExecuteCommand(command, arguments, result))
        {
            result.SetStatus(lldb::eReturnStatusFailed);
            g_services->Output(DEBUG_OUTPUT_ERROR, "SOS command '%s' not found\n", command);
        }

        return result.Succeeded();
    }
};

bool
sosCommandInitialize(lldb::SBDebugger debugger)
{
    g_services->AddCommand("sos", new sosCommand(), "Executes various coreclr debugging commands. Use the syntax 'sos <command - name> <args>'. For more information, see 'soshelp'.");
    g_services->AddCommand("ext", new sosCommand(), "Executes various coreclr debugging commands. Use the syntax 'sos <command - name> <args>'. For more information, see 'soshelp'.");
    g_services->AddManagedCommand("analyzeoom", "Provides a stack trace of managed code only.");
    g_services->AddManagedCommand("bpmd", "Creates a breakpoint at the specified managed method in the specified module.");
    g_services->AddManagedCommand("assemblies", "Lists the managed modules in the process.");
    g_services->AddManagedCommand("clrmodules", "Lists the managed modules in the process.");
    g_services->AddManagedCommand("clrstack", "Provides a stack trace of managed code only.");
    g_services->AddManagedCommand("clrthreads", "Lists the managed threads running.");
    g_services->AddManagedCommand("clru", "Displays an annotated disassembly of a managed method.");
    g_services->AddManagedCommand("crashinfo", "Displays the Native AOT crash info.");
    g_services->AddManagedCommand("dbgout", "Enables/disables (-off) internal SOS logging.");
    g_services->AddManagedCommand("dumpalc", "Displays details about a collectible AssemblyLoadContext to which the specified object is loaded.");
    g_services->AddManagedCommand("dumparray", "Displays details about a managed array.");
    g_services->AddManagedCommand("dumpasync", "Displays information about async \"stacks\" on the garbage-collected heap.");
    g_services->AddManagedCommand("dumpassembly", "Displays details about an assembly.");
    g_services->AddManagedCommand("dumpccw", "Displays information about a COM Callable Wrapper.");
    g_services->AddManagedCommand("dumpclass", "Displays information about a EE class structure at the specified address.");
    g_services->AddManagedCommand("dumpdelegate", "Displays information about a delegate.");
    g_services->AddManagedCommand("dumpdomain", "Displays assemblies in all AppDomains or in the specified AppDomain.");
    g_services->AddManagedCommand("dumpgcdata", "Displays information about the GC data.");
    g_services->AddManagedCommand("dumpheap", "Displays info about the garbage-collected heap and collection statistics about objects.");
    g_services->AddManagedCommand("dumphttp", "Displays information about HTTP requests.");
    g_services->AddManagedCommand("dumprequests", "Displays all currently active incoming HTTP requests.");
    g_services->AddManagedCommand("dumpil", "Displays the Microsoft intermediate language (MSIL) that's associated with a managed method.");
    g_services->AddManagedCommand("dumplog", "Writes the contents of an in-memory stress log to the specified file.");
    g_services->AddManagedCommand("dumpmd", "Displays information about a MethodDesc structure at the specified address.");
    g_services->AddManagedCommand("dumpmodule", "Displays information about a managed module.");
    g_services->AddManagedCommand("dumpmt", "Displays information about a method table at the specified address.");
    PCSTR dumpObjAliases[] = { "do" };
    g_services->AddCommand("dumpobj", "Displays info about an object at the specified address.", dumpObjAliases, ARRAY_SIZE(dumpObjAliases));
    g_services->AddManagedCommand("dumprcw", "Displays information about a Runtime Callable Wrapper.");
    g_services->AddManagedCommand("dumpruntimetypes", "Finds all System.RuntimeType objects in the GC heap and prints the type name and MethodTable they refer too.");
    g_services->AddManagedCommand("dumpsig", "Dumps the signature of a method or field.");
    g_services->AddManagedCommand("dumpsigelem", "Dumps a single element of a signature object.");
    g_services->AddManagedCommand("dumpstack", "Displays a native and managed stack trace.");
    g_services->AddManagedCommand("dumpstackobjects", "Displays all managed objects found within the bounds of the current stack.");
    g_services->AddManagedCommand("dso", "Displays all managed objects found within the bounds of the current stack.");
    g_services->AddManagedCommand("dumpvc", "Displays info about the fields of a value class.");
    g_services->AddManagedCommand("eeheap", "Displays info about process memory consumed by internal runtime data structures.");
    g_services->AddManagedCommand("eestack", "Runs dumpstack on all threads in the process.");
    g_services->AddManagedCommand("eeversion", "Displays information about the runtime and SOS versions.");
    g_services->AddManagedCommand("ehinfo", "Displays the exception handling blocks in a JIT-ed method.");
    g_services->AddManagedCommand("finalizequeue", "Displays all objects registered for finalization.");
    g_services->AddManagedCommand("findappdomain", "Attempts to resolve the AppDomain of a GC object.");
    g_services->AddManagedCommand("findroots", "Finds and displays object roots across GC collections.");
    g_services->AddManagedCommand("gchandles", "Displays statistics about garbage collector handles in the process.");
    g_services->AddManagedCommand("gcheapstat", "Displays statistics about garbage collector.");
    g_services->AddManagedCommand("gcinfo", "Displays info JIT GC encoding for a method.");
    g_services->AddManagedCommand("gcroot", "Displays info about references (or roots) to an object at the specified address.");
    g_services->AddManagedCommand("gcwhere", "Displays the location in the GC heap of the specified address.");
    g_services->AddManagedCommand("histclear", "Releases any resources used by the family of Hist commands.");
    g_services->AddManagedCommand("histinit", "Initializes the SOS structures from the stress log saved in the debuggee.");
    g_services->AddManagedCommand("histobj", "Examines all stress log relocation records and displays the chain of garbage collection relocations that may have led to the address passed in as an argument.");
    g_services->AddManagedCommand("histobjfind", "Displays all the log entries that reference an object at the specified address.");
    g_services->AddManagedCommand("histroot", "Displays information related to both promotions and relocations of the specified root.");
    g_services->AddManagedCommand("histstats", "Displays stress log stats.");
    g_services->AddManagedCommand("ip2md", "Displays the MethodDesc structure at the specified address in code that has been JIT-compiled.");
    g_services->AddManagedCommand("listnearobj", "Displays the object preceding and succeeding the specified address.");
    g_services->AddManagedCommand("loadsymbols", "Loads the .NET Core native module symbols.");
    g_services->AddManagedCommand("logging", "Enables/disables internal SOS logging.");
    g_services->AddManagedCommand("name2ee", "Displays the MethodTable structure and EEClass structure for the specified type or method in the specified module.");
    g_services->AddManagedCommand("objsize", "Displays the size of the specified object.");
    g_services->AddManagedCommand("pathto", "Displays the GC path from <root> to <target>.");
    g_services->AddManagedCommand("pe", "Displays and formats fields of any object derived from the Exception class at the specified address.");
    g_services->AddManagedCommand("printexception", "Displays and formats fields of any object derived from the Exception class at the specified address.");
    g_services->AddManagedCommand("runtimes", "Lists the runtimes in the target or change the default runtime.");
    g_services->AddManagedCommand("stoponcatch", "Target process will break the next time a managed exception is caught during execution.");
    g_services->AddManagedCommand("setclrpath", "Sets the path to load the runtime DAC/DBI files.");
    g_services->AddManagedCommand("setsymbolserver", "Enables the symbol server support ");
    g_services->AddManagedCommand("soshelp", "Displays all available commands when no parameter is specified, or displays detailed help information about the specified command: 'soshelp <command>'.");
    g_services->AddManagedCommand("sosstatus", "Displays the global SOS status.");
    g_services->AddManagedCommand("sosflush", "Resets the internal cached state.");
    g_services->AddManagedCommand("syncblk", "Displays the SyncBlock holder info.");
    g_services->AddManagedCommand("threadpool", "Displays info about the runtime thread pool.");
    g_services->AddManagedCommand("threadstate", "Decodes a thread state bitmask.");
    g_services->AddManagedCommand("token2ee", "Displays the MethodTable structure and MethodDesc structure for the specified token and module.");
    g_services->AddManagedCommand("verifyheap", "Checks the GC heap for signs of corruption.");
    g_services->AddManagedCommand("verifyobj", "Checks the object that is passed as an argument for signs of corruption.");
    g_services->AddManagedCommand("traverseheap", "Writes out heap information to a file in a format understood by the CLR Profiler.");
    return true;
}
