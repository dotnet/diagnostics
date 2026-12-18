// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#include <cstdarg>
#include <cstdlib>
#include <algorithm>
#include <string.h>
#include <string>
#include <dlfcn.h>
#if defined(__APPLE__)
#include <mach-o/loader.h>
#endif
#include "sosplugin.h"
#include "arrayholder.h"

#define CONVERT_FROM_SIGN_EXTENDED(offset) ((ULONG_PTR)(offset))

// Return what dbgeng returns for Linux modules that don't have a timestamp/checksum
#define InvalidTimeStamp    0xFFFFFFFE;
#define InvalidChecksum     0xFFFFFFFF;

#ifndef PAGE_SIZE
#define PAGE_SIZE 0x1000
#endif

#undef PAGE_MASK
#define PAGE_MASK (~(PAGE_SIZE-1))

char *g_coreclrDirectory = nullptr;
char *g_pluginModuleDirectory = nullptr;

LldbDebuggerServices::LldbDebuggerServices(lldb::SBDebugger debugger) :
    m_ref(1),
    m_debugger(debugger),
    m_interpreter(debugger.GetCommandInterpreter()),
    m_currentProcess(nullptr),
    m_currentThread(nullptr),
    m_currentStopId(0),
    m_processId(0),
    m_threadInfoInitialized(false),
    m_currentResult(nullptr),
    m_sectionCacheStopId(UINT32_MAX)
{
    ClearCache();

    lldb::SBProcess process = GetCurrentProcess();
    if (process.IsValid())
    {
        m_currentStopId = process.GetStopID();
    }
}

LldbDebuggerServices::~LldbDebuggerServices()
{
}

//----------------------------------------------------------------------------
// IUnknown
//----------------------------------------------------------------------------

HRESULT
LldbDebuggerServices::QueryInterface(
    REFIID InterfaceId,
    PVOID* Interface
    )
{
    if (InterfaceId == __uuidof(IUnknown) ||
        InterfaceId == __uuidof(ILldbDebuggerServices))
    {
        *Interface = static_cast<ILldbDebuggerServices*>(this);
        AddRef();
        return S_OK;
    }
    else
    {
        *Interface = NULL;
        return E_NOINTERFACE;
    }
}

ULONG
LldbDebuggerServices::AddRef()
{
    LONG ref = InterlockedIncrement(&m_ref);
    return ref;
}

ULONG
LldbDebuggerServices::Release()
{
    LONG ref = InterlockedDecrement(&m_ref);
    if (ref == 0)
    {
        delete this;
    }
    return ref;
}

//----------------------------------------------------------------------------
// ILldbDebuggerServices
//----------------------------------------------------------------------------

PCSTR
LldbDebuggerServices::GetCoreClrDirectory()
{
    if (g_coreclrDirectory == nullptr)
    {
        lldb::SBTarget target = m_debugger.GetSelectedTarget();
        if (target.IsValid())
        {
            const char *coreclrModule = MAKEDLLNAME_A("coreclr");
            lldb::SBFileSpec fileSpec;
            fileSpec.SetFilename(coreclrModule);

            lldb::SBModule module = target.FindModule(fileSpec);
            if (module.IsValid())
            {
                const char *directory = module.GetFileSpec().GetDirectory();
                std::string path(directory);
                path.append("/");

                g_coreclrDirectory = strdup(path.c_str());
            }
        }
    }
    return g_coreclrDirectory;
}

ULONG64
LldbDebuggerServices::GetExpression(
    PCSTR exp)
{
    ULONG64 value = 0;
    EvaluateExpression(exp, &value);
    return value;
}

HRESULT STDMETHODCALLTYPE
LldbDebuggerServices::EvaluateExpression(PCSTR exp, PULONG64 value)
{
    *value = 0;
    if (exp == nullptr)
    {
        return E_INVALIDARG;
    }

    lldb::SBFrame frame = GetCurrentFrame();
    if (!frame.IsValid())
    {
        return E_FAIL;
    }

    ULONG64 result = 0;
    lldb::SBError error;
    std::string str;

    // To be compatible with windbg/dbgeng, we need to emulate the default
    // hex radix (because sos prints addresses and other hex values without
    // the 0x) by first prepending 0x and if that fails use the actual
    // undecorated expression.
    str.append("0x");
    str.append(exp);

    result = GetExpression(frame, error, str.c_str());
    if (error.Fail())
    {
        result = GetExpression(frame, error, exp);
    }

    if (error.Fail())
        return E_FAIL;
    *value = result;
    return S_OK;
}

// Internal function
ULONG64
LldbDebuggerServices::GetExpression(
    /* const */ lldb::SBFrame& frame,
    lldb::SBError& error,
    PCSTR exp)
{
    ULONG64 result = 0;

    lldb::SBValue value = frame.EvaluateExpression(exp, lldb::eNoDynamicValues);
    error = value.GetError();
    if (value.IsValid())
    {
        result = value.GetValueAsUnsigned(error);
    }
    else if (error.Success())
    {
        error.SetErrorString("Invalid expression result");
    }

    return result;
}

//
// lldb doesn't have a way or API to unwind an arbitary context (IP, SP)
// and return the next frame so we have to stick with the native frames
// lldb has found and find the closest frame to the incoming context SP.
//
HRESULT
LldbDebuggerServices::VirtualUnwind(
    DWORD threadID,
    ULONG32 contextSize,
    PBYTE context)
{
    lldb::SBProcess process;
    lldb::SBThread thread;

    if (context == NULL || contextSize < sizeof(DT_CONTEXT))
    {
        return E_INVALIDARG;
    }

    process = GetCurrentProcess();
    if (!process.IsValid())
    {
        return E_FAIL;
    }

    thread = process.GetThreadByID(threadID);
    if (!thread.IsValid())
    {
        Output(DEBUG_OUTPUT_ERROR, "VirtualUnwind %08x GetThreadById FAILED\n", threadID);
        return E_FAIL;
    }

    DT_CONTEXT *dtcontext = (DT_CONTEXT*)context;
    lldb::SBFrame frameFound;

#ifdef TARGET_AMD64
    DWORD64 spToFind = dtcontext->Rsp;
#elif TARGET_X86
    DWORD spToFind = dtcontext->Esp;
#elif TARGET_ARM
    DWORD spToFind = dtcontext->Sp;
#elif TARGET_ARM64
    DWORD64 spToFind = dtcontext->Sp;
#elif TARGET_RISCV64
    DWORD64 spToFind = dtcontext->Sp;
#elif TARGET_LOONGARCH64
    DWORD64 spToFind = dtcontext->Sp;
#else
#error "spToFind undefined for this platform"
#endif

    int numFrames = thread.GetNumFrames();
    for (int i = 0; i < numFrames; i++)
    {
        lldb::SBFrame frame = thread.GetFrameAtIndex(i);
        if (!frame.IsValid())
        {
            break;
        }
        lldb::addr_t sp = frame.GetSP();

        if ((i + 1) < numFrames)
        {
            lldb::SBFrame frameNext = thread.GetFrameAtIndex(i + 1);
            if (frameNext.IsValid())
            {
                lldb::addr_t spNext = frameNext.GetSP();

                // An exact match of the current frame's SP would be nice
                // but sometimes the incoming context is between lldb frames
                if (spToFind >= sp && spToFind < spNext)
                {
                    frameFound = frameNext;
                    break;
                }
            }
        }
    }

    if (!frameFound.IsValid())
    {
        Output(DEBUG_OUTPUT_ERROR, "VirtualUnwind %08x spToFind %016lx\n", threadID, spToFind);
        return E_FAIL;
    }

    GetContextFromFrame(frameFound, dtcontext);

    return S_OK;
}

HRESULT
LldbDebuggerServices::GetDebuggerStackTrace(
    ULONG32 sysId,
    PDEBUGGER_STACK_FRAME frames,
    ULONG framesSize,
    PULONG framesFilled)
{
    if (framesFilled == nullptr || (frames == nullptr && framesSize > 0))
    {
        return E_INVALIDARG;
    }

    *framesFilled = 0;
    lldb::SBThread thread = GetThreadBySystemId(sysId);
    if (!thread.IsValid())
    {
        return E_FAIL;
    }

    for (ULONG index = 0; index < framesSize; index++)
    {
        lldb::SBFrame frame = thread.GetFrameAtIndex(index);
        if (!frame.IsValid())
        {
            break;
        }

        lldb::addr_t stackPointer = frame.GetSP();
        frames[index].InstructionPointer = frame.GetPC();
        frames[index].StackPointer = stackPointer != LLDB_INVALID_ADDRESS ? stackPointer : 0;
        (*framesFilled)++;
    }
    return S_OK;
}

bool
ExceptionBreakpointCallback(
    void *baton,
    lldb::SBProcess &process,
    lldb::SBThread &thread,
    lldb::SBBreakpointLocation &location)
{
    lldb::SBProcess* savedProcess = g_services->SetCurrentProcess(&process);
    lldb::SBThread* savedThread = g_services->SetCurrentThread(&thread);
    g_services->FlushCheck();

    HRESULT status = ((PFN_EXCEPTION_CALLBACK)baton)(g_services);

    // S_OK requests a stop and S_FALSE requests continuation. Stop on errors so
    // notification-processing failures remain visible to the debugger.
    bool result = status != S_FALSE;

    g_services->SetCurrentProcess(savedProcess);
    g_services->SetCurrentThread(savedThread);

    return result;
}

lldb::SBBreakpoint g_exceptionbp;

HRESULT
LldbDebuggerServices::SetExceptionCallback(
    PFN_EXCEPTION_CALLBACK callback)
{
    if (!g_exceptionbp.IsValid())
    {
        lldb::SBTarget target = m_debugger.GetSelectedTarget();
        if (!target.IsValid())
        {
            return E_FAIL;
        }
        lldb::SBBreakpoint exceptionbp = target.BreakpointCreateForException(lldb::LanguageType::eLanguageTypeC_plus_plus, false, true);
        if (!exceptionbp.IsValid())
        {
            return E_FAIL;
        }
#ifdef FLAGS_ANONYMOUS_ENUM
        exceptionbp.AddName("DoNotDeleteOrDisable");
#endif
        exceptionbp.SetCallback(ExceptionBreakpointCallback, (void *)callback);
        g_exceptionbp = exceptionbp;
    }
    return S_OK;
}

HRESULT
LldbDebuggerServices::ClearExceptionCallback()
{
    if (g_exceptionbp.IsValid())
    {
        lldb::SBTarget target = m_debugger.GetSelectedTarget();
        if (!target.IsValid())
        {
            return E_FAIL;
        }
        target.BreakpointDelete(g_exceptionbp.GetID());
        g_exceptionbp = lldb::SBBreakpoint();
    }
    return S_OK;
}

//----------------------------------------------------------------------------
// IDebugControl2
//----------------------------------------------------------------------------

// Checks for a user interrupt, such a Ctrl-C
// or stop button.
// This method is reentrant.
HRESULT
LldbDebuggerServices::GetInterrupt()
{
    return E_FAIL;
}

// Sends output through clients
// output callbacks if the mask is allowed
// by the current output control mask and
// according to the output distribution
// settings.
HRESULT
LldbDebuggerServices::Output(
    ULONG mask,
    PCSTR format,
    ...)
{
    va_list args;
    va_start (args, format);
    HRESULT result = InternalOutputVaList(mask, format, args);
    va_end (args);
    return result;
}

HRESULT
LldbDebuggerServices::OutputVaList(
    ULONG mask,
    PCSTR format,
    va_list args)
{
    // Just output the string; ignore args. It is always formatted by SOS.
    OutputString(mask, format);
    return S_OK;
}

// The following methods allow direct control
// over the distribution of the given output
// for situations where something other than
// the default is desired.  These methods require
// extra work in the engine so they should
// only be used when necessary.
HRESULT
LldbDebuggerServices::ControlledOutput(
    ULONG outputControl,
    ULONG mask,
    PCSTR format,
    ...)
{
    va_list args;
    va_start (args, format);
    HRESULT result = ControlledOutputVaList(outputControl, mask, format, args);
    va_end (args);
    return result;
}

HRESULT
LldbDebuggerServices::ControlledOutputVaList(
    ULONG outputControl,
    ULONG mask,
    PCSTR format,
    va_list args)
{
    return OutputVaList(mask, format, args);
}

// Returns information about the debuggee such
// as user vs. kernel, dump vs. live, etc.
HRESULT
LldbDebuggerServices::GetDebuggeeType(
    PULONG debugClass,
    PULONG qualifier)
{
    *debugClass = DEBUG_CLASS_USER_WINDOWS;
    *qualifier = 0;

    lldb::SBProcess process = GetCurrentProcess();
    if (process.IsValid())
    {
        const char* pluginName = process.GetPluginName();
        if ((strcmp(pluginName, "elf-core") == 0) || (strcmp(pluginName, "mach-o-core") == 0))
        {
            *qualifier = DEBUG_DUMP_FULL;
        }
    }

    return S_OK;
}

// Returns the page size for the currently executing
// processor context.  The page size may vary between
// processor types.
HRESULT
LldbDebuggerServices::GetPageSize(
    PULONG size)
{
    *size = PAGE_SIZE;
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetProcessorType(
    PULONG type)
{
#ifdef TARGET_AMD64
    *type = IMAGE_FILE_MACHINE_AMD64;
#elif TARGET_ARM
    *type = IMAGE_FILE_MACHINE_ARMNT;
#elif TARGET_ARM64
    *type = IMAGE_FILE_MACHINE_ARM64;
#elif TARGET_X86
    *type = IMAGE_FILE_MACHINE_I386;
#elif TARGET_RISCV64
    *type = IMAGE_FILE_MACHINE_RISCV64;
#elif TARGET_LOONGARCH64
    *type = IMAGE_FILE_MACHINE_LOONGARCH64;
#else
#error "Unsupported target"
#endif
    return S_OK;
}

HRESULT
LldbDebuggerServices::Execute(
    ULONG outputControl,
    PCSTR command,
    ULONG flags)
{
    lldb::SBCommandReturnObject result;
    lldb::ReturnStatus status = m_interpreter.HandleCommand(command, result);
    return status <= lldb::eReturnStatusSuccessContinuingResult ? S_OK : E_FAIL;
}

HRESULT
LldbDebuggerServices::GetLastEventInformation(
    PULONG type,
    PULONG processId,
    PULONG threadId,
    PVOID extraInformation,
    ULONG extraInformationSize,
    PULONG extraInformationUsed,
    PSTR description,
    ULONG descriptionSize,
    PULONG descriptionUsed)
{
    if (type == NULL || processId == NULL || threadId == NULL)
    {
        return E_INVALIDARG;
    }

    *type = DEBUG_EVENT_EXCEPTION;
    *processId = 0;
    *threadId = 0;

    if (extraInformationUsed != nullptr)
    {
        *extraInformationUsed = sizeof(DEBUG_LAST_EVENT_INFO_EXCEPTION);
    }

    if (extraInformation == nullptr)
    {
        return S_OK;
    }

    if (extraInformationSize < sizeof(DEBUG_LAST_EVENT_INFO_EXCEPTION))
    {
        return E_INVALIDARG;
    }

    DEBUG_LAST_EVENT_INFO_EXCEPTION *pdle = (DEBUG_LAST_EVENT_INFO_EXCEPTION *)extraInformation;
    pdle->FirstChance = 1;
    lldb::SBError error;

    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        return E_FAIL;
    }
    lldb::SBThread thread = GetCurrentThread();
    if (!thread.IsValid())
    {
        return E_FAIL;
    }
    InitializeThreadInfo(process);

    *processId = GetProcessId(process);
    HRESULT hr = GetThreadId(thread, threadId);
    if (FAILED(hr))
    {
        return hr;
    }

    SpecialDiagInfoHeader header;
    size_t read = process.ReadMemory(SpecialDiagInfoAddress, &header, sizeof(header), error);
    if ((error.Fail() || read != sizeof(header) ||
         strncmp(header.Signature, SPECIAL_DIAGINFO_SIGNATURE, sizeof(SPECIAL_DIAGINFO_SIGNATURE)) != 0)
        && SpecialDiagInfoAddress != SpecialDiagInfoLegacyAddress)
    {
        // Fall back to the legacy address for dumps produced by older createdump binaries.
        error.Clear();
        read = process.ReadMemory(SpecialDiagInfoLegacyAddress, &header, sizeof(header), error);
    }
    if (error.Fail() || read != sizeof(header))
    {
        Output(DEBUG_OUTPUT_WARNING, "Special diagnostics info read failed\n");
        return E_FAIL;
    }
    if (strncmp(header.Signature, SPECIAL_DIAGINFO_SIGNATURE, sizeof(SPECIAL_DIAGINFO_SIGNATURE)) != 0)
    {
        Output(DEBUG_OUTPUT_WARNING, "Special diagnostics info signature invalid\n");
        return E_FAIL;
    }
    if (header.Version < SPECIAL_DIAGINFO_VERSION || header.ExceptionRecordAddress == 0)
    {
        Output(DEBUG_OUTPUT_WARNING, "No exception record in special diagnostics info\n");
        return E_FAIL;
    }
    read = process.ReadMemory(header.ExceptionRecordAddress, &pdle->ExceptionRecord, sizeof(pdle->ExceptionRecord), error);
    if (error.Fail() || read != sizeof(pdle->ExceptionRecord))
    {
        Output(DEBUG_OUTPUT_WARNING, "Exception record in special diagnostics info read failed\n");
        return E_FAIL;
    }

    return S_OK;
}

HRESULT
LldbDebuggerServices::Disassemble(
    ULONG64 offset,
    ULONG flags,
    PSTR buffer,
    ULONG bufferSize,
    PULONG disassemblySize,
    PULONG64 endOffset)
{
    lldb::SBInstruction instruction;
    lldb::SBInstructionList list;
    lldb::SBTarget target;
    lldb::SBAddress address;
    lldb::SBError error;
    lldb::SBData data;
    std::string str;
    HRESULT hr = S_OK;
    ULONG size = 0;
    uint8_t byte;
    int cch;

    // lldb doesn't expect sign-extended address
    offset = CONVERT_FROM_SIGN_EXTENDED(offset);

    if (buffer == NULL)
    {
        hr = E_INVALIDARG;
        goto exit;
    }
    *buffer = 0;

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }
    address = target.ResolveLoadAddress(offset);
    if (!address.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }
    list = target.ReadInstructions(address, 1, "intel");
    if (!list.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }
    instruction = list.GetInstructionAtIndex(0);
    if (!instruction.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }
    cch = snprintf(buffer, bufferSize, "%016llx ", (unsigned long long)offset);
    buffer += cch;
    bufferSize -= cch;

    size = instruction.GetByteSize();
    data = instruction.GetData(target);
    for (ULONG i = 0; i < size && bufferSize > 0; i++)
    {
        byte = data.GetUnsignedInt8(error, i);
        if (error.Fail())
        {
            hr = E_FAIL;
            goto exit;
        }
        cch = snprintf(buffer, bufferSize, "%02x", byte);
        buffer += cch;
        bufferSize -= cch;
    }
    // Pad the data bytes to 16 chars
    cch = size * 2;
    while (bufferSize > 0)
    {
        *buffer++ = ' ';
        bufferSize--;
        if (++cch >= 21)
            break;
    }

    cch = snprintf(buffer, bufferSize, "%s", instruction.GetMnemonic(target));
    buffer += cch;
    bufferSize -= cch;

    // Pad the mnemonic to 8 chars
    while (bufferSize > 0)
    {
        *buffer++ = ' ';
        bufferSize--;
        if (++cch >= 8)
            break;
    }
    snprintf(buffer, bufferSize, "%s\n", instruction.GetOperands(target));

exit:
    if (disassemblySize != NULL)
    {
        *disassemblySize = size;
    }
    if (endOffset != NULL)
    {
        *endOffset = offset + size;
    }
    return hr;
}

//----------------------------------------------------------------------------
// IDebugControl4
//----------------------------------------------------------------------------

HRESULT
LldbDebuggerServices::GetContextStackTrace(
    PVOID startContext,
    ULONG startContextSize,
    PDEBUG_STACK_FRAME frames,
    ULONG framesSize,
    PVOID frameContexts,
    ULONG frameContextsSize,
    ULONG frameContextsEntrySize,
    PULONG framesFilled)
{
    DT_CONTEXT *currentContext = (DT_CONTEXT*)frameContexts;
    PDEBUG_STACK_FRAME currentFrame = frames;
    lldb::SBThread thread;
    lldb::SBFrame frame;
    ULONG cFrames = 0;
    HRESULT hr = S_OK;

    // Doesn't support a starting context
    if (startContext != NULL || frames == NULL || frameContexts == NULL || frameContextsEntrySize != sizeof(DT_CONTEXT))
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    thread = GetCurrentThread();
    if (!thread.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    frame = thread.GetFrameAtIndex(0);
    for (uint32_t i = 0; i < thread.GetNumFrames(); i++)
    {
        if (!frame.IsValid() || (cFrames > framesSize) || ((char *)currentContext > ((char *)frameContexts + frameContextsSize)))
        {
            break;
        }
        lldb::SBFrame framePrevious;
        lldb::SBFrame frameNext;

        currentFrame->InstructionOffset = frame.GetPC();
        currentFrame->StackOffset = frame.GetSP();

        currentFrame->FuncTableEntry = 0;
        currentFrame->Params[0] = 0;
        currentFrame->Params[1] = 0;
        currentFrame->Params[2] = 0;
        currentFrame->Params[3] = 0;
        currentFrame->Virtual = i == 0 ? TRUE : FALSE;
        currentFrame->FrameNumber = frame.GetFrameID();

        frameNext = thread.GetFrameAtIndex(i + 1);
        if (frameNext.IsValid())
        {
            currentFrame->ReturnOffset = frameNext.GetPC();
        }

        if (framePrevious.IsValid())
        {
            currentFrame->FrameOffset = framePrevious.GetSP();
        }
        else
        {
            currentFrame->FrameOffset = frame.GetSP();
        }

        GetContextFromFrame(frame, currentContext);

        framePrevious = frame;
        frame = frameNext;
        currentContext++;
        currentFrame++;
        cFrames++;
    }

exit:
    if (framesFilled != NULL)
    {
        *framesFilled = cFrames;
    }
    return hr;
}

//----------------------------------------------------------------------------
// IDebugDataSpaces
//----------------------------------------------------------------------------

HRESULT
LldbDebuggerServices::ReadVirtual(
    ULONG64 offset,
    PVOID buffer,
    ULONG bufferSize,
    PULONG pbytesRead)
{
    lldb::SBError error;
    size_t bytesRead = 0;
    ULONG64 nextPageStart;

    // Reading 0 bytes must succeed
    if (bufferSize == 0)
    {
        if (pbytesRead)
        {
            *pbytesRead = 0;
        }
        return S_OK;
    }

    // lldb doesn't expect sign-extended address
    offset = CONVERT_FROM_SIGN_EXTENDED(offset);

    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        goto exit;
    }

    // Try the full read and return if successful
    bytesRead = process.ReadMemory(offset, buffer, bufferSize, error);
    if (error.Success())
    {
        goto exit;
    }

    // As it turns out the lldb ReadMemory API doesn't do partial reads and the SOS
    // caching depends on that behavior. Round up to the next page boundary and attempt
    // to read up to the page boundaries.
    nextPageStart = (offset + PAGE_SIZE) & PAGE_MASK;
    bytesRead = 0;

    while (bufferSize > 0)
    {
        size_t size = nextPageStart - offset;
        if (size > bufferSize)
        {
            size = bufferSize;
        }
        size_t read = process.ReadMemory(offset, buffer, size, error);

        bytesRead += read;
        offset += read;
        buffer = (BYTE*)buffer + read;
        bufferSize -= read;
        nextPageStart += PAGE_SIZE;

        if (!error.Success())
        {
            break;
        }
    }

    // If the read isn't complete, try reading directly from native modules in the address range.
    // For dumps that don't include code/data segments (e.g., MachO core files) this is the common
    // path: a sorted, cached SectionRange table is binary-searched instead of iterating
    // numModules x numSections per call.
    if (bufferSize > 0)
    {
        lldb::SBTarget target = process.GetTarget();
        if (target.IsValid())
        {
            size_t sectionBytesRead = 0;
            if (ReadFromSectionCache(target, offset, bufferSize, buffer, error, sectionBytesRead))
            {
                bytesRead += sectionBytesRead;
            }
        }
    }

exit:
    if (pbytesRead)
    {
        *pbytesRead = bytesRead;
    }
    return bytesRead > 0 ? S_OK : E_FAIL;
}

void
LldbDebuggerServices::EnsureSectionRanges(lldb::SBTarget& target)
{
    if (m_sectionCacheStopId == m_currentStopId)
    {
        return;
    }

    m_sectionRanges.clear();

    uint32_t numModules = target.GetNumModules();
    m_sectionRanges.reserve(numModules * 8);

    for (uint32_t i = 0; i < numModules; i++)
    {
        lldb::SBModule module = target.GetModuleAtIndex(i);
        uint32_t numSections = module.GetNumSections();
        for (uint32_t j = 0; j < numSections; j++)
        {
            lldb::SBSection section = module.GetSectionAtIndex(j);
            lldb::addr_t loadAddr = section.GetLoadAddress(target);
            if (loadAddr == LLDB_INVALID_ADDRESS)
            {
                continue;
            }
            lldb::addr_t size = section.GetByteSize();
            if (size == 0)
            {
                continue;
            }
            // Guard against pathological section sizes that would overflow the address space.
            if (size > UINT64_MAX - loadAddr)
            {
                continue;
            }
            SectionRange range;
            range.loadAddr = loadAddr;
            range.endAddr = loadAddr + size;
            range.section = section;
            m_sectionRanges.push_back(range);
        }
    }

    std::sort(m_sectionRanges.begin(), m_sectionRanges.end(),
        [](const SectionRange& a, const SectionRange& b) { return a.loadAddr < b.loadAddr; });

    m_sectionCacheStopId = m_currentStopId;
}

bool
LldbDebuggerServices::ReadFromSectionCache(
    lldb::SBTarget& target,
    uint64_t offset,
    uint32_t size,
    void* buffer,
    lldb::SBError& error,
    size_t& bytesRead)
{
    EnsureSectionRanges(target);
    if (m_sectionRanges.empty())
    {
        return false;
    }

    // Reject reads whose end address would overflow uint64_t — preserves the
    // containment check below from wrapping under the section.
    if (size > UINT64_MAX - offset)
    {
        return false;
    }
    uint64_t endOffset = offset + size;
    // Find first entry with loadAddr > offset; the candidate is the previous entry.
    auto it = std::upper_bound(m_sectionRanges.begin(), m_sectionRanges.end(), offset,
        [](uint64_t value, const SectionRange& entry) { return value < entry.loadAddr; });
    if (it == m_sectionRanges.begin())
    {
        return false;
    }
    --it;

    // Original logic used (offset >= loadAddr) && (endOffset < endAddr); preserve it.
    if (offset < it->loadAddr || endOffset >= it->endAddr)
    {
        return false;
    }

    lldb::SBSection section = it->section;
    lldb::SBData sectionData = section.GetSectionData(offset - it->loadAddr, size);
    if (!sectionData.IsValid())
    {
        return false;
    }
    bytesRead = sectionData.ReadRawData(error, 0, buffer, size);
    return bytesRead > 0;
}

HRESULT
LldbDebuggerServices::WriteVirtual(
    ULONG64 offset,
    PVOID buffer,
    ULONG bufferSize,
    PULONG bytesWritten)
{
    lldb::SBError error;
    size_t written = 0;

    // lldb doesn't expect sign-extended address
    offset = CONVERT_FROM_SIGN_EXTENDED(offset);

    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        goto exit;
    }

    written = process.WriteMemory(offset, buffer, bufferSize, error);

exit:
    if (bytesWritten)
    {
        *bytesWritten = written;
    }
    return error.Success() || (written != 0) ? S_OK : E_FAIL;
}

//----------------------------------------------------------------------------
// IDebugSymbols
//----------------------------------------------------------------------------

HRESULT
LldbDebuggerServices::GetSymbolOptions(
    PULONG options)
{
    *options = SYMOPT_LOAD_LINES;
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetNameByOffset(
    ULONG64 offset,
    PSTR nameBuffer,
    ULONG nameBufferSize,
    PULONG nameSize,
    PULONG64 displacement)
{
    return GetNameByOffset(DEBUG_ANY_ID, offset, nameBuffer, nameBufferSize, nameSize, displacement);
}

HRESULT
LldbDebuggerServices::GetNameByOffset(
    ULONG moduleIndex,
    ULONG64 offset,
    PSTR nameBuffer,
    ULONG nameBufferSize,
    PULONG nameSize,
    PULONG64 displacement)
{
    ULONG64 disp = DEBUG_INVALID_OFFSET;
    HRESULT hr = S_OK;

    lldb::SBTarget target;
    lldb::SBAddress address;
    lldb::SBModule module;
    lldb::SBFileSpec file;
    lldb::SBSymbol symbol;
    std::string str;

    // lldb doesn't expect sign-extended address
    offset = CONVERT_FROM_SIGN_EXTENDED(offset);

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    // If module index is invalid, add module name to symbol
    if (moduleIndex == DEBUG_ANY_ID)
    {
        address = target.ResolveLoadAddress(offset);
        if (!address.IsValid())
        {
            hr = E_INVALIDARG;
            goto exit;
        }

        module = address.GetModule();
        if (!module.IsValid())
        {
            hr = E_FAIL;
            goto exit;
        }

        file = module.GetFileSpec();
        if (file.IsValid())
        {
            str.append(file.GetFilename());
        }
    }
    else
    {
        module = target.GetModuleAtIndex(moduleIndex);
        if (!module.IsValid())
        {
            hr = E_INVALIDARG;
            goto exit;
        }

        address = target.ResolveLoadAddress(offset);
        if (!address.IsValid())
        {
            hr = E_INVALIDARG;
            goto exit;
        }

        if (module != address.GetModule())
        {
            hr = E_INVALIDARG;
            goto exit;
        }
    }

    symbol = address.GetSymbol();
    if (!symbol.IsValid())
    {
        // Local Mach-O symbols in a separate dSYM are not exposed through the loaded module.
        lldb::SBAddress moduleHeaderAddress = module.GetObjectFileHeaderAddress();
        lldb::addr_t moduleFileAddress = moduleHeaderAddress.GetFileAddress();
        lldb::addr_t moduleLoadAddress = moduleHeaderAddress.GetLoadAddress(target);
        if (moduleHeaderAddress.IsValid() &&
            moduleFileAddress != LLDB_INVALID_ADDRESS &&
            moduleLoadAddress != LLDB_INVALID_ADDRESS &&
            offset >= moduleLoadAddress)
        {
            lldb::SBModuleSpec moduleSpec;
            moduleSpec.SetFileSpec(module.GetSymbolFileSpec());
            lldb::SBModule symbolModule(moduleSpec);
            if (symbolModule.IsValid())
            {
                lldb::addr_t symbolFileAddress = moduleFileAddress + offset - moduleLoadAddress;
                lldb::SBAddress symbolAddress = symbolModule.ResolveFileAddress(symbolFileAddress);
                if (symbolAddress.IsValid())
                {
                    address = symbolAddress;
                    symbol = address.GetSymbol();
                }
            }
        }
    }
    if (symbol.IsValid())
    {
        lldb::SBAddress startAddress = symbol.GetStartAddress();
        if (startAddress.IsValid())
        {
            disp = address.GetOffset() - startAddress.GetOffset();

            const char *name = symbol.GetName();
            if (name)
            {
                if (file.IsValid())
                {
                    str.append("!");
                }
                str.append(name);
            }
        }
    }

    str.append(1, '\0');

exit:
    if (nameSize)
    {
        *nameSize = str.length();
    }
    if (nameBuffer)
    {
        str.copy(nameBuffer, nameBufferSize);
    }
    if (displacement)
    {
        *displacement = disp;
    }
    return hr;
}

HRESULT
LldbDebuggerServices::GetNumberModules(
    PULONG loaded,
    PULONG unloaded)
{
    ULONG numModules = 0;
    HRESULT hr = S_OK;

    lldb::SBTarget target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    numModules = target.GetNumModules();

exit:
    if (loaded)
    {
        *loaded = numModules;
    }
    if (unloaded)
    {
        *unloaded = 0;
    }
    return hr;
}

HRESULT LldbDebuggerServices::GetModuleByIndex(
    ULONG index,
    PULONG64 base)
{
    lldb::SBTarget target;
    lldb::SBModule module;

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        return E_INVALIDARG;
    }

    module = target.GetModuleAtIndex(index);
    if (!module.IsValid())
    {
        return E_INVALIDARG;
    }

    if (base)
    {
        ULONG64 moduleBase = GetModuleBase(target, module);
        if (moduleBase == UINT64_MAX)
        {
            return E_INVALIDARG;
        }
        *base = moduleBase;
    }
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetModuleByModuleName(
    PCSTR name,
    ULONG startIndex,
    PULONG index,
    PULONG64 base)
{
    lldb::SBTarget target;
    lldb::SBModule module;
    lldb::SBFileSpec fileSpec;
    fileSpec.SetFilename(name);

    if (startIndex != 0)
    {
        return E_INVALIDARG;
    }

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        return E_INVALIDARG;
    }

    module = target.FindModule(fileSpec);
    if (!module.IsValid())
    {
        return E_INVALIDARG;
    }

    if (base)
    {
        ULONG64 moduleBase = GetModuleBase(target, module);
        if (moduleBase == UINT64_MAX)
        {
            return E_INVALIDARG;
        }
        *base = moduleBase;
    }

    if (index)
    {
        *index = 0;
        int numModules = target.GetNumModules();
        for (int mi = 0; mi < numModules; mi++)
        {
            lldb::SBModule mod = target.GetModuleAtIndex(mi);
            if (module == mod)
            {
                *index = mi;
                break;
            }
        }
    }

    return S_OK;
}

HRESULT
LldbDebuggerServices::GetModuleByOffset(
    ULONG64 offset,
    ULONG startIndex,
    PULONG index,
    PULONG64 base)
{
    lldb::SBTarget target;
    int numModules;

    // lldb doesn't expect sign-extended address
    offset = CONVERT_FROM_SIGN_EXTENDED(offset);

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        return E_INVALIDARG;
    }

    numModules = target.GetNumModules();
    for (int mi = startIndex; mi < numModules; mi++)
    {
        lldb::SBModule module = target.GetModuleAtIndex(mi);

        int numSections = module.GetNumSections();
        for (int si = 0; si < numSections; si++)
        {
            lldb::SBSection section = module.GetSectionAtIndex(si);
            if (section.IsValid())
            {
                lldb::addr_t baseAddress = section.GetLoadAddress(target);
                if (baseAddress != LLDB_INVALID_ADDRESS)
                {
                    if (offset >= baseAddress)
                    {
                        if ((offset - baseAddress) < section.GetByteSize())
                        {
                            if (index)
                            {
                                *index = mi;
                            }
                            if (base)
                            {
#if !defined(__APPLE__)
                                baseAddress -= section.GetFileOffset();
#endif
                                *base = baseAddress;
                            }
                            return S_OK;
                        }
                    }
                }
            }
        }
    }

    return E_FAIL;
}

HRESULT
LldbDebuggerServices::GetModuleNames(
    ULONG index,
    ULONG64 base,
    PSTR imageNameBuffer,
    ULONG imageNameBufferSize,
    PULONG imageNameSize,
    PSTR moduleNameBuffer,
    ULONG moduleNameBufferSize,
    PULONG moduleNameSize,
    PSTR loadedImageNameBuffer,
    ULONG loadedImageNameBufferSize,
    PULONG loadedImageNameSize)
{
    lldb::SBTarget target;
    lldb::SBFileSpec fileSpec;

    // lldb doesn't expect sign-extended address
    base = CONVERT_FROM_SIGN_EXTENDED(base);

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        return E_INVALIDARG;
    }
    if (index != DEBUG_ANY_ID)
    {
        lldb::SBModule module = target.GetModuleAtIndex(index);
        if (module.IsValid())
        {
            fileSpec = module.GetFileSpec();
        }
    }
    else
    {
        int numModules = target.GetNumModules();
        for (int mi = 0; mi < numModules; mi++)
        {
            lldb::SBModule module = target.GetModuleAtIndex(mi);
            if (module.IsValid())
            {
                ULONG64 moduleBase = GetModuleBase(target, module);
                if (base == moduleBase)
                {
                    fileSpec = module.GetFileSpec();
                    break;
                }
            }
        }
    }
    if (!fileSpec.IsValid())
    {
        return E_INVALIDARG;
    }
    if (imageNameBuffer)
    {
        int size = fileSpec.GetPath(imageNameBuffer, imageNameBufferSize);
        if (imageNameSize)
        {
            *imageNameSize = size + 1; // include null
        }
    }
    if (moduleNameBuffer)
    {
        const char *fileName = fileSpec.GetFilename();
        if (fileName == NULL)
        {
            fileName = "";
        }
        stpncpy(moduleNameBuffer, fileName, moduleNameBufferSize);
        if (moduleNameSize)
        {
            *moduleNameSize = strlen(fileName) + 1;
        }
    }
    if (loadedImageNameBuffer)
    {
        int size = fileSpec.GetPath(loadedImageNameBuffer, loadedImageNameBufferSize);
        if (loadedImageNameSize)
        {
            *loadedImageNameSize = size + 1; // include null
        }
    }
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetLineByOffset(
    ULONG64 offset,
    PULONG fileLine,
    PSTR fileBuffer,
    ULONG fileBufferSize,
    PULONG fileSize,
    PULONG64 displacement)
{
    ULONG64 disp = DEBUG_INVALID_OFFSET;
    HRESULT hr = S_OK;
    ULONG line = 0;

    lldb::SBTarget target;
    lldb::SBAddress address;
    lldb::SBFileSpec file;
    lldb::SBLineEntry lineEntry;
    std::string str;

    // lldb doesn't expect sign-extended address
    offset = CONVERT_FROM_SIGN_EXTENDED(offset);

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    address = target.ResolveLoadAddress(offset);
    if (!address.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    if (displacement)
    {
        lldb::SBSymbol symbol = address.GetSymbol();
        if (symbol.IsValid())
        {
            lldb::SBAddress startAddress = symbol.GetStartAddress();
            if (startAddress.IsValid())
            {
                disp = address.GetOffset() - startAddress.GetOffset();
            }
        }
    }

    lineEntry = address.GetLineEntry();
    if (!lineEntry.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    line = lineEntry.GetLine();
    file = lineEntry.GetFileSpec();
    if (file.IsValid())
    {
        str.append(file.GetDirectory());
        str.append(1, '/');
        str.append(file.GetFilename());
    }

    str.append(1, '\0');

exit:
    if (fileLine)
    {
        *fileLine = line;
    }
    if (fileSize)
    {
        *fileSize = str.length();
    }
    if (fileBuffer)
    {
        str.copy(fileBuffer, fileBufferSize);
    }
    if (displacement)
    {
        *displacement = disp;
    }
    return hr;
}

HRESULT
LldbDebuggerServices::GetSourceFileLineOffsets(
    PCSTR file,
    PULONG64 buffer,
    ULONG bufferLines,
    PULONG fileLines)
{
    if (fileLines != NULL)
    {
        *fileLines = (ULONG)-1;
    }
    return E_NOTIMPL;
}

HRESULT
LldbDebuggerServices::FindSourceFile(
    ULONG startElement,
    PCSTR file,
    ULONG flags,
    PULONG foundElement,
    PSTR buffer,
    ULONG bufferSize,
    PULONG foundSize)
{
    return E_NOTIMPL;
}

// Internal functions

ULONG64
LldbDebuggerServices::GetModuleBase(
    /* const */ lldb::SBTarget& target,
    /* const */ lldb::SBModule& module)
{
    // Find the first section with an valid base address
    int numSections = module.GetNumSections();
    for (int si = 0; si < numSections; si++)
    {
        lldb::SBSection section = module.GetSectionAtIndex(si);
        if (section.IsValid())
        {
            lldb::addr_t baseAddress = section.GetLoadAddress(target);
            if (baseAddress != LLDB_INVALID_ADDRESS)
            {
#if !defined(__APPLE__)
                baseAddress -= section.GetFileOffset();
#endif
                return baseAddress;
            }
        }
    }

    lldb::SBAddress headerAddress = module.GetObjectFileHeaderAddress();
    if (headerAddress.IsValid())
    {
        lldb::addr_t moduleAddress = headerAddress.GetLoadAddress(target);
        if (moduleAddress != 0)
        {
            return moduleAddress;
        }
    }

    return UINT64_MAX;
}

ULONG64
LldbDebuggerServices::GetModuleSize(
    /* const */ lldb::SBTarget& target,
    ULONG64 baseAddress,
    /* const */ lldb::SBModule& module)
{
    ULONG64 size = 0;

    // Include section alignment gaps in the module range.
    int numSections = module.GetNumSections();
    for (int si = 0; si < numSections; si++)
    {
        lldb::SBSection section = module.GetSectionAtIndex(si);
        if (section.IsValid())
        {
#if defined(__APPLE__)
            if (strcmp(section.GetName(), "__LINKEDIT") == 0)
            {
                continue;
            }
 #endif
            lldb::addr_t sectionAddress = section.GetLoadAddress(target);
            lldb::addr_t sectionSize = section.GetByteSize();
            if (sectionAddress == LLDB_INVALID_ADDRESS ||
                sectionAddress < baseAddress ||
                sectionSize > UINT64_MAX - sectionAddress)
            {
                continue;
            }
            size = std::max(size, sectionAddress + sectionSize - baseAddress);
        }
    }
    // For core dumps lldb doesn't return the section sizes when it
    // doesn't have access to the actual module file, but SOS (like
    // the SymbolReader code) still needs a non-zero module size.
    return size != 0 ? size : LONG_MAX;
}

//----------------------------------------------------------------------------
// IDebugSystemObjects
//----------------------------------------------------------------------------

HRESULT
LldbDebuggerServices::GetCurrentProcessSystemId(
    PULONG sysId)
{
    if (sysId == NULL)
    {
        return E_INVALIDARG;
    }

    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        *sysId = 0;
        return E_FAIL;
    }

    InitializeThreadInfo(process);

    *sysId = GetProcessId(process);
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetCurrentThreadId(
    PULONG id)
{
    if (id == NULL)
    {
        return E_INVALIDARG;
    }

    lldb::SBThread thread = GetCurrentThread();
    if (!thread.IsValid())
    {
        *id = 0;
        return E_FAIL;
    }

    *id = thread.GetIndexID();
    return S_OK;
}

HRESULT
LldbDebuggerServices::SetCurrentThreadId(
    ULONG id)
{
    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        return E_FAIL;
    }

    if (!process.SetSelectedThreadByIndexID(id))
    {
        return E_FAIL;
    }

    return S_OK;
}

HRESULT
LldbDebuggerServices::GetCurrentThreadSystemId(
    PULONG sysId)
{
    if (sysId == NULL)
    {
        return E_INVALIDARG;
    }

    lldb::SBThread thread = GetCurrentThread();
    if (!thread.IsValid())
    {
        *sysId = 0;
        return E_FAIL;
    }

    return GetThreadId(thread, sysId);
}

HRESULT
LldbDebuggerServices::GetThreadIdBySystemId(
    ULONG sysId,
    PULONG threadId)
{

    if (threadId == NULL)
    {
        return E_INVALIDARG;
    }

    lldb::SBThread thread = GetThreadBySystemId(sysId);
    if (!thread.IsValid())
    {
        *threadId = 0;
        return E_FAIL;
    }

    *threadId = thread.GetIndexID();
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetThreadContextBySystemId(
    /* in */ ULONG32 sysId,
    /* in */ ULONG32 contextFlags,
    /* in */ ULONG32 contextSize,
    /* out */ PBYTE context)
{
    lldb::SBProcess process;
    lldb::SBThread thread;
    lldb::SBFrame frame;
    DT_CONTEXT *dtcontext;
    HRESULT hr = E_FAIL;

    if (context == NULL || contextSize < sizeof(DT_CONTEXT))
    {
        goto exit;
    }
    memset(context, 0, contextSize);

    thread = GetThreadBySystemId(sysId);
    if (!thread.IsValid())
    {
        goto exit;
    }

    frame = thread.GetFrameAtIndex(0);
    if (!frame.IsValid())
    {
        goto exit;
    }

    dtcontext = (DT_CONTEXT*)context;
    dtcontext->ContextFlags = contextFlags;

    GetContextFromFrame(frame, dtcontext);
    hr = S_OK;

exit:
    return hr;
}

// Internal function
void
LldbDebuggerServices::GetContextFromFrame(
    /* const */ lldb::SBFrame& frame,
    DT_CONTEXT *dtcontext)
{
#ifdef TARGET_AMD64
    dtcontext->Rip = frame.GetPC();
    dtcontext->Rsp = frame.GetSP();
    dtcontext->Rbp = frame.GetFP();
    dtcontext->EFlags = GetRegister(frame, "rflags");

    dtcontext->Rax = GetRegister(frame, "rax");
    dtcontext->Rbx = GetRegister(frame, "rbx");
    dtcontext->Rcx = GetRegister(frame, "rcx");
    dtcontext->Rdx = GetRegister(frame, "rdx");
    dtcontext->Rsi = GetRegister(frame, "rsi");
    dtcontext->Rdi = GetRegister(frame, "rdi");
    dtcontext->R8 = GetRegister(frame, "r8");
    dtcontext->R9 = GetRegister(frame, "r9");
    dtcontext->R10 = GetRegister(frame, "r10");
    dtcontext->R11 = GetRegister(frame, "r11");
    dtcontext->R12 = GetRegister(frame, "r12");
    dtcontext->R13 = GetRegister(frame, "r13");
    dtcontext->R14 = GetRegister(frame, "r14");
    dtcontext->R15 = GetRegister(frame, "r15");

    dtcontext->SegCs = GetRegister(frame, "cs");
    dtcontext->SegSs = GetRegister(frame, "ss");
    dtcontext->SegDs = GetRegister(frame, "ds");
    dtcontext->SegEs = GetRegister(frame, "es");
    dtcontext->SegFs = GetRegister(frame, "fs");
    dtcontext->SegGs = GetRegister(frame, "gs");
#elif TARGET_ARM
    dtcontext->Pc = frame.GetPC();
    dtcontext->Sp = frame.GetSP();
    dtcontext->Lr = GetRegister(frame, "lr");
    dtcontext->Cpsr = GetRegister(frame, "cpsr");

    dtcontext->R0 = GetRegister(frame, "r0");
    dtcontext->R1 = GetRegister(frame, "r1");
    dtcontext->R2 = GetRegister(frame, "r2");
    dtcontext->R3 = GetRegister(frame, "r3");
    dtcontext->R4 = GetRegister(frame, "r4");
    dtcontext->R5 = GetRegister(frame, "r5");
    dtcontext->R6 = GetRegister(frame, "r6");
    dtcontext->R7 = GetRegister(frame, "r7");
    dtcontext->R8 = GetRegister(frame, "r8");
    dtcontext->R9 = GetRegister(frame, "r9");
    dtcontext->R10 = GetRegister(frame, "r10");
    dtcontext->R11 = GetRegister(frame, "r11");
    dtcontext->R12 = GetRegister(frame, "r12");
#elif TARGET_ARM64
    dtcontext->Pc = frame.GetPC();
    dtcontext->Sp = frame.GetSP();
    dtcontext->Lr = GetRegister(frame, "x30");
    dtcontext->Fp = GetRegister(frame, "x29");
    dtcontext->Cpsr = GetRegister(frame, "cpsr");

    dtcontext->X0 = GetRegister(frame, "x0");
    dtcontext->X1 = GetRegister(frame, "x1");
    dtcontext->X2 = GetRegister(frame, "x2");
    dtcontext->X3 = GetRegister(frame, "x3");
    dtcontext->X4 = GetRegister(frame, "x4");
    dtcontext->X5 = GetRegister(frame, "x5");
    dtcontext->X6 = GetRegister(frame, "x6");
    dtcontext->X7 = GetRegister(frame, "x7");
    dtcontext->X8 = GetRegister(frame, "x8");
    dtcontext->X9 = GetRegister(frame, "x9");
    dtcontext->X10 = GetRegister(frame, "x10");
    dtcontext->X11 = GetRegister(frame, "x11");
    dtcontext->X12 = GetRegister(frame, "x12");
    dtcontext->X13 = GetRegister(frame, "x13");
    dtcontext->X14 = GetRegister(frame, "x14");
    dtcontext->X15 = GetRegister(frame, "x15");
    dtcontext->X16 = GetRegister(frame, "x16");
    dtcontext->X17 = GetRegister(frame, "x17");
    dtcontext->X18 = GetRegister(frame, "x18");
    dtcontext->X19 = GetRegister(frame, "x19");
    dtcontext->X20 = GetRegister(frame, "x20");
    dtcontext->X21 = GetRegister(frame, "x21");
    dtcontext->X22 = GetRegister(frame, "x22");
    dtcontext->X23 = GetRegister(frame, "x23");
    dtcontext->X24 = GetRegister(frame, "x24");
    dtcontext->X25 = GetRegister(frame, "x25");
    dtcontext->X26 = GetRegister(frame, "x26");
    dtcontext->X27 = GetRegister(frame, "x27");
    dtcontext->X28 = GetRegister(frame, "x28");
#elif TARGET_X86
    dtcontext->Eip = frame.GetPC();
    dtcontext->Esp = frame.GetSP();
    dtcontext->Ebp = frame.GetFP();
    dtcontext->EFlags = GetRegister(frame, "eflags");

    dtcontext->Edi = GetRegister(frame, "edi");
    dtcontext->Esi = GetRegister(frame, "esi");
    dtcontext->Ebx = GetRegister(frame, "ebx");
    dtcontext->Edx = GetRegister(frame, "edx");
    dtcontext->Ecx = GetRegister(frame, "ecx");
    dtcontext->Eax = GetRegister(frame, "eax");

    dtcontext->SegCs = GetRegister(frame, "cs");
    dtcontext->SegSs = GetRegister(frame, "ss");
    dtcontext->SegDs = GetRegister(frame, "ds");
    dtcontext->SegEs = GetRegister(frame, "es");
    dtcontext->SegFs = GetRegister(frame, "fs");
    dtcontext->SegGs = GetRegister(frame, "gs");
#elif TARGET_LOONGARCH64
    dtcontext->Pc = frame.GetPC();
    dtcontext->Sp = frame.GetSP();
    dtcontext->Ra = GetRegister(frame, "ra");
    dtcontext->Fp = GetRegister(frame, "fp");

    dtcontext->R0 = GetRegister(frame, "r0");
    dtcontext->Tp = GetRegister(frame, "tp");
    dtcontext->A0 = GetRegister(frame, "a0");
    dtcontext->A1 = GetRegister(frame, "a1");
    dtcontext->A2 = GetRegister(frame, "a2");
    dtcontext->A3 = GetRegister(frame, "a3");
    dtcontext->A4 = GetRegister(frame, "a4");
    dtcontext->A5 = GetRegister(frame, "a5");
    dtcontext->A6 = GetRegister(frame, "a6");
    dtcontext->A7 = GetRegister(frame, "a7");
    dtcontext->T0 = GetRegister(frame, "t0");
    dtcontext->T1 = GetRegister(frame, "t1");
    dtcontext->T2 = GetRegister(frame, "t2");
    dtcontext->T3 = GetRegister(frame, "t3");
    dtcontext->T4 = GetRegister(frame, "t4");
    dtcontext->T5 = GetRegister(frame, "t5");
    dtcontext->T6 = GetRegister(frame, "t6");
    dtcontext->T7 = GetRegister(frame, "t7");
    dtcontext->T8 = GetRegister(frame, "t8");
    dtcontext->X0 = GetRegister(frame, "x0");
    dtcontext->S0 = GetRegister(frame, "s0");
    dtcontext->S1 = GetRegister(frame, "s1");
    dtcontext->S2 = GetRegister(frame, "s2");
    dtcontext->S3 = GetRegister(frame, "s3");
    dtcontext->S4 = GetRegister(frame, "s4");
    dtcontext->S5 = GetRegister(frame, "s5");
    dtcontext->S6 = GetRegister(frame, "s6");
    dtcontext->S7 = GetRegister(frame, "s7");
    dtcontext->S8 = GetRegister(frame, "s8");
#endif
}

// Internal function
DWORD_PTR
LldbDebuggerServices::GetRegister(
    /* const */ lldb::SBFrame& frame,
    const char *name)
{
    lldb::SBValue regValue = frame.FindRegister(name);

    lldb::SBError error;
    DWORD_PTR result = regValue.GetValueAsUnsigned(error);

    return result;
}

//----------------------------------------------------------------------------
// IDebugRegisters
//----------------------------------------------------------------------------

HRESULT
LldbDebuggerServices::GetValueByName(
    PCSTR name,
    PDWORD_PTR debugValue)
{
    lldb::SBFrame frame = GetCurrentFrame();
    if (!frame.IsValid())
    {
        *debugValue = 0;
        return E_FAIL;
    }

    lldb::SBValue value = frame.FindRegister(name);
    if (!value.IsValid())
    {
        *debugValue = 0;
        return E_FAIL;
    }

    *debugValue = value.GetValueAsUnsigned();
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetInstructionOffset(
    PULONG64 offset)
{
    lldb::SBFrame frame = GetCurrentFrame();
    if (!frame.IsValid())
    {
        *offset = 0;
        return E_FAIL;
    }

    *offset = frame.GetPC();
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetStackOffset(
    PULONG64 offset)
{
    lldb::SBFrame frame = GetCurrentFrame();
    if (!frame.IsValid())
    {
        *offset = 0;
        return E_FAIL;
    }

    *offset = frame.GetSP();
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetFrameOffset(
    PULONG64 offset)
{
    lldb::SBFrame frame = GetCurrentFrame();
    if (!frame.IsValid())
    {
        *offset = 0;
        return E_FAIL;
    }

    *offset = frame.GetFP();
    return S_OK;
}

//----------------------------------------------------------------------------
// ILldbDebuggerServices
//----------------------------------------------------------------------------

void
LldbDebuggerServices::LoadNativeSymbols(
    lldb::SBTarget target,
    lldb::SBModule module,
    PFN_MODULE_LOAD_CALLBACK callback)
{
    if (module.IsValid())
    {
        const char* directory = nullptr;
        const char* filename = nullptr;

        lldb::SBFileSpec symbolFileSpec = module.GetSymbolFileSpec();
        if (symbolFileSpec.IsValid())
        {
            directory = symbolFileSpec.GetDirectory();
            filename = symbolFileSpec.GetFilename();
        }
        else {
            lldb::SBFileSpec fileSpec = module.GetFileSpec();
            if (fileSpec.IsValid())
            {
                directory = fileSpec.GetDirectory();
                filename = fileSpec.GetFilename();
            }
        }

        if (directory != nullptr && filename != nullptr)
        {
            ULONG64 moduleAddress = GetModuleBase(target, module);
            if (moduleAddress != UINT64_MAX)
            {
                std::string path(directory);
                path.append("/");
                path.append(filename);

                int moduleSize = GetModuleSize(target, moduleAddress, module);

                callback(&module, path.c_str(), moduleAddress, moduleSize);
            }
        }
    }
}

HRESULT
LldbDebuggerServices::LoadNativeSymbols(
    bool runtimeOnly,
    PFN_MODULE_LOAD_CALLBACK callback)
{
    if (runtimeOnly)
    {
        lldb::SBTarget target = m_debugger.GetSelectedTarget();
        if (target.IsValid())
        {
            const char *coreclrModule = MAKEDLLNAME_A("coreclr");
            lldb::SBFileSpec fileSpec;
            fileSpec.SetFilename(coreclrModule);

            lldb::SBModule module = target.FindModule(fileSpec);
            LoadNativeSymbols(target, module, callback);
        }
    }
    else
    {
        uint32_t numTargets = m_debugger.GetNumTargets();
        for (int ti = 0; ti < numTargets; ti++)
        {
            lldb::SBTarget target = m_debugger.GetTargetAtIndex(ti);
            if (target.IsValid())
            {
                uint32_t numModules = target.GetNumModules();
                for (int mi = 0; mi < numModules; mi++)
                {
                    lldb::SBModule module = target.GetModuleAtIndex(mi);
                    LoadNativeSymbols(target, module, callback);
                }
            }
        }
    }
    return S_OK;
}

HRESULT
LldbDebuggerServices::AddModuleSymbol(
    void* param,
    const char* symbolFileName)
{
    std::string command;
    command.append("target symbols add ");
    command.append(symbolFileName);

    return Execute(DEBUG_EXECUTE_NOT_LOGGED, command.c_str(), 0);
}

HRESULT LldbDebuggerServices::GetModuleInfo(
    ULONG index,
    PULONG64 pBase,
    PULONG64 pSize,
    PULONG pTimestamp,
    PULONG pChecksum)
{
    lldb::SBTarget target;
    lldb::SBModule module;

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        return E_INVALIDARG;
    }
    module = target.GetModuleAtIndex(index);
    if (!module.IsValid())
    {
        return E_INVALIDARG;
    }
    ULONG64 moduleBase = GetModuleBase(target, module);
    if (pBase)
    {
        if (moduleBase == UINT64_MAX)
        {
            return E_INVALIDARG;
        }
        *pBase = moduleBase;
    }
    if (pSize)
    {
        *pSize = GetModuleSize(target, moduleBase, module);
    }
    if (pTimestamp)
    {
        *pTimestamp = InvalidTimeStamp;
    }
    if (pChecksum)
    {
        *pChecksum = InvalidChecksum;
    }
    return S_OK;
}

#define VersionBufferSize 1024

HRESULT
LldbDebuggerServices::GetModuleVersionInformation(
    ULONG index,
    ULONG64 base,
    PCSTR item,
    PVOID buffer,
    ULONG bufferSize,
    PULONG versionInfoSize)
{
    // Only support a narrow set of argument values
    if (index == DEBUG_ANY_ID || buffer == nullptr || versionInfoSize != nullptr)
    {
        return E_INVALIDARG;
    }
    lldb::SBTarget target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        return E_INVALIDARG;
    }
    lldb::SBModule module = target.GetModuleAtIndex(index);
    if (!module.IsValid())
    {
        return E_INVALIDARG;
    }
    const char* versionString = nullptr;
    lldb::SBValue value;
    lldb::SBData data;

    value = module.FindFirstGlobalVariable(target, "sccsid");
    if (value.IsValid())
    {
        data = value.GetData();
        if (data.IsValid())
        {
            lldb::SBError error;
            versionString = data.GetString(error, 0);
            if (error.Fail())
            {
                versionString = nullptr;
            }
        }
    }

    ArrayHolder<char> versionBuffer = nullptr;
    if (versionString == nullptr)
    {
        versionBuffer = new char[VersionBufferSize];

        int numSections = module.GetNumSections();
        for (int si = 0; si < numSections; si++)
        {
            lldb::SBSection section = module.GetSectionAtIndex(si);
            if (GetVersionStringFromSection(target, section, versionBuffer.GetPtr()))
            {
                versionString = versionBuffer;
                break;
            }
        }
    }

    if (versionString == nullptr)
    {
        return E_FAIL;
    }

    if (strcmp(item, "\\") == 0)
    {
        if (bufferSize < sizeof(VS_FIXEDFILEINFO))
        {
            return E_INVALIDARG;
        }
        DWORD major, minor, build, revision;
        if (sscanf(versionString, "@(#)Version %u.%u.%u.%u", &major, &minor, &build, &revision) != 4)
        {
            return E_FAIL;
        }
        memset(buffer, 0, sizeof(VS_FIXEDFILEINFO));
        ((VS_FIXEDFILEINFO*)buffer)->dwFileVersionMS = MAKELONG(minor, major);
        ((VS_FIXEDFILEINFO*)buffer)->dwFileVersionLS = MAKELONG(revision, build);
    }
    else if (strcmp(item, "\\StringFileInfo\\040904B0\\FileVersion") == 0)
    {
        if (bufferSize < (strlen(versionString) - sizeof("@(#)Version")))
        {
            return E_INVALIDARG;
        }
        stpncpy((char*)buffer, versionString + sizeof("@(#)Version"), bufferSize);
    }
    else
    {
        return E_INVALIDARG;
    }
    return S_OK;
}

lldb::SBBreakpoint g_runtimeLoadedBp;

bool
RuntimeLoadedBreakpointCallback(
    void *baton,
    lldb::SBProcess &process,
    lldb::SBThread &thread,
    lldb::SBBreakpointLocation &location)
{
    lldb::SBProcess* savedProcess = g_services->SetCurrentProcess(&process);
    lldb::SBThread* savedThread = g_services->SetCurrentThread(&thread);
    g_services->FlushCheck();

    bool result = ((PFN_RUNTIME_LOADED_CALLBACK)baton)(g_services) == S_OK;

    g_services->SetCurrentProcess(savedProcess);
    g_services->SetCurrentThread(savedThread);

    // Clear the breakpoint
    if (g_runtimeLoadedBp.IsValid())
    {
        process.GetTarget().BreakpointDelete(g_runtimeLoadedBp.GetID());
        g_runtimeLoadedBp = lldb::SBBreakpoint();
    }

    // Continue the process
    if (result)
    {
        lldb::SBError error = process.Continue();
        result = error.Success();
    }
    return result;
}

HRESULT
LldbDebuggerServices::SetRuntimeLoadedCallback(
    PFN_RUNTIME_LOADED_CALLBACK callback)
{
    if (!g_runtimeLoadedBp.IsValid())
    {
        lldb::SBTarget target = m_debugger.GetSelectedTarget();
        if (!target.IsValid())
        {
            return E_FAIL;
        }
        // By the time the host calls coreclr_execute_assembly, the coreclr DAC table should be initialized so DAC can be loaded.
        lldb::SBBreakpoint runtimeLoadedBp = target.BreakpointCreateByName("coreclr_execute_assembly", MAKEDLLNAME_A("coreclr"));
        if (!runtimeLoadedBp.IsValid())
        {
            return E_FAIL;
        }
#ifdef FLAGS_ANONYMOUS_ENUM
        runtimeLoadedBp.AddName("DoNotDeleteOrDisable");
#endif
        runtimeLoadedBp.SetCallback(RuntimeLoadedBreakpointCallback, (void *)callback);
        g_runtimeLoadedBp = runtimeLoadedBp;
    }
    return S_OK;
}

//----------------------------------------------------------------------------
// IDebuggerServices
//----------------------------------------------------------------------------

HRESULT LldbDebuggerServices::GetOperatingSystem(
    ILldbDebuggerServices::OperatingSystem* operatingSystem)
{
    if (operatingSystem == nullptr)
    {
        return E_INVALIDARG;
    }
#if defined(__APPLE__)
    *operatingSystem = ILldbDebuggerServices::OperatingSystem::OSX;
#elif defined(__linux__)
    *operatingSystem = ILldbDebuggerServices::OperatingSystem::Linux;
#else
    *operatingSystem = ILldbDebuggerServices::OperatingSystem::Unknown;
#endif
    return S_OK;
}

class ExtensionCommand : public lldb::SBCommandPluginInterface
{
    const char *m_commandName;

public:
    ExtensionCommand(const char* commandName)
    {
        m_commandName = strdup(commandName);
    }

    ~ExtensionCommand()
    {
        g_services->Output(DEBUG_OUTPUT_ERROR, "~ExtensionCommand %s\n", m_commandName);
    }

    virtual bool
    DoExecute (lldb::SBDebugger debugger,
               char** arguments,
               lldb::SBCommandReturnObject &result)
    {
        LldbDebuggerServices::CurrentResultScope resultScope(g_services, &result);
        ILldbHostServices* hostservices = GetHostServices();
        if (hostservices == nullptr)
        {
            g_services->Output(DEBUG_OUTPUT_ERROR, "Unrecognized command '%s' because NativeAOT extension initialization failed.\n", m_commandName);
            result.SetStatus(lldb::eReturnStatusFailed);
            return false;
        }
        std::string commandArguments;
        if (arguments != nullptr)
        {
            for (const char* arg = *arguments; arg != nullptr; arg = *(++arguments))
            {
                commandArguments.append(arg);
                commandArguments.append(" ");
            }
        }
        g_services->FlushCheck();
        HRESULT hr = hostservices->DispatchCommand(m_commandName, commandArguments.c_str());
        if (hr != S_OK)
        {
            result.SetStatus(lldb::eReturnStatusFailed);
            return false;
        }
        result.SetStatus(lldb::eReturnStatusSuccessFinishResult);
        return result.Succeeded();
    }
};

HRESULT
LldbDebuggerServices::AddCommand(
    PCSTR commandName,
    PCSTR help,
    PCSTR aliases[],
    int numberOfAliases)
{
    if (commandName == nullptr)
    {
        return E_INVALIDARG;
    }
    // Check if it is a lldb command or alias
    if (m_interpreter.CommandExists(commandName) || m_interpreter.AliasExists(commandName))
    {
        return E_PENDING;
    }
    // Check if it one of our user commands (the above functions don't see user commands)
    if (m_commands.find(commandName) != m_commands.end())
    {
        return E_PENDING;
    }
    ExtensionCommand* extensionCommand = new ExtensionCommand(commandName);
    lldb::SBCommand command = AddCommand(commandName, extensionCommand, help);
    if (!command.IsValid())
    {
        return E_INVALIDARG;
    }
    if (aliases != nullptr)
    {
        for (int i = 0; i < numberOfAliases; i++)
        {
            if (!m_interpreter.CommandExists(aliases[i]) && !m_interpreter.AliasExists(aliases[i]))
            {
                lldb::SBCommand alias = AddCommand(aliases[i], extensionCommand, help);
                if (!alias.IsValid())
                {
                    return E_INVALIDARG;
                }
            }
        }
    }
    return S_OK;
}

void
LldbDebuggerServices::OutputString(
    ULONG mask,
    PCSTR str)
{
    if (m_currentResult != nullptr)
    {
        // Write to the SBCommandReturnObject so programmatic callers
        // (e.g. Python scripts using HandleCommand) can capture the output.
        // Use Printf to avoid the extra newline that PutCString appends.
        m_currentResult->Printf("%s", str);
    }
    else
    {
        // No result object - write directly to the console file handles.
        FILE* file;
        if (mask == DEBUG_OUTPUT_ERROR)
        {
            file = m_debugger.GetErrorFileHandle();
        }
        else
        {
            file = m_debugger.GetOutputFileHandle();
        }
        fputs(str, file);
        fflush(file);
    }
}

HRESULT
LldbDebuggerServices::GetNumberThreads(
    PULONG number)
{
    if (number == nullptr)
    {
        return E_INVALIDARG;
    }
    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        *number = 0;
        return E_UNEXPECTED;
    }
    *number = process.GetNumThreads();
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetThreadIdsByIndex(
    ULONG start,
    ULONG count,
    PULONG ids,
    PULONG sysIds)
{
    lldb::SBProcess process = GetCurrentProcess();
    if (!process.IsValid())
    {
        return E_UNEXPECTED;
    }
    uint32_t number = process.GetNumThreads();
    if (start >= number || start + count > number)
    {
        return E_INVALIDARG;
    }
    for (uint32_t index = start; index < start + count; index++)
    {
        lldb::SBThread thread = process.GetThreadAtIndex(index);
        if (!thread.IsValid())
        {
            return E_UNEXPECTED;
        }
        if (ids != nullptr)
        {
            ids[index - start] = thread.GetIndexID();
        }
        if (sysIds != nullptr)
        {
            HRESULT hr = GetThreadId(thread, &sysIds[index - start]);
            if (FAILED(hr))
            {
                // On macOS arm64 dumps without SpecialThreadInfo, individual threads can
                // have unmappable IDs; report 0 so valid threads are still enumerated.
                sysIds[index - start] = 0;
            }
        }
    }
    return S_OK;
}

HRESULT
LldbDebuggerServices::SetCurrentThreadSystemId(
    ULONG sysId)
{
    lldb::SBThread thread = GetThreadBySystemId(sysId);
    if (!thread.IsValid())
    {
        return E_FAIL;
    }
    if (!thread.GetProcess().SetSelectedThread(thread))
    {
        return E_FAIL;
    }
    return S_OK;
}

HRESULT
LldbDebuggerServices::GetThreadTeb(
    ULONG sysId,
    PULONG64 pteb)
{
    return E_NOTIMPL;
}

HRESULT
LldbDebuggerServices::GetSymbolPath(
    PSTR buffer,
    ULONG bufferSize,
    PULONG pathSize)
{
    return E_NOTIMPL;
}

HRESULT
LldbDebuggerServices::GetSymbolByOffset(
    ULONG moduleIndex,
    ULONG64 offset,
    PSTR nameBuffer,
    ULONG nameBufferSize,
    PULONG nameSize,
    PULONG64 displacement)
{
    return GetNameByOffset(moduleIndex, offset, nameBuffer, nameBufferSize, nameSize, displacement);
}

HRESULT
LldbDebuggerServices::GetOffsetBySymbol(
    ULONG moduleIndex,
    PCSTR name,
    PULONG64 offset)
{
    HRESULT hr = S_OK;

    lldb::SBTarget target;
    lldb::SBModule module;
    lldb::SBSymbol symbol;
    lldb::SBAddress startAddress;
    bool symbolFromSeparateFile = false;

    if (offset == nullptr)
    {
        hr = E_INVALIDARG;
        goto exit;
    }
    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }
    module = target.GetModuleAtIndex(moduleIndex);
    if (!module.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }
    symbol = module.FindSymbol(name);
    if (!symbol.IsValid())
    {
        // Local Mach-O symbols in a separate dSYM are not exposed through the loaded module.
        lldb::SBModuleSpec moduleSpec;
        moduleSpec.SetFileSpec(module.GetSymbolFileSpec());
        lldb::SBModule symbolModule(moduleSpec);
        if (symbolModule.IsValid())
        {
            symbol = symbolModule.FindSymbol(name);
            symbolFromSeparateFile = symbol.IsValid();
        }
        if (!symbol.IsValid())
        {
            hr = E_INVALIDARG;
            goto exit;
        }
    }
    startAddress = symbol.GetStartAddress();
    if (!startAddress.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }
    if (symbolFromSeparateFile)
    {
        lldb::SBAddress moduleHeaderAddress = module.GetObjectFileHeaderAddress();
        lldb::addr_t symbolFileAddress = startAddress.GetFileAddress();
        lldb::addr_t moduleFileAddress = moduleHeaderAddress.GetFileAddress();
        lldb::addr_t moduleLoadAddress = moduleHeaderAddress.GetLoadAddress(target);
        if (!moduleHeaderAddress.IsValid() ||
            symbolFileAddress == LLDB_INVALID_ADDRESS ||
            moduleFileAddress == LLDB_INVALID_ADDRESS ||
            moduleLoadAddress == LLDB_INVALID_ADDRESS ||
            symbolFileAddress < moduleFileAddress)
        {
            hr = E_INVALIDARG;
            goto exit;
        }
        *offset = moduleLoadAddress + symbolFileAddress - moduleFileAddress;
    }
    else
    {
        *offset = startAddress.GetLoadAddress(target);
    }
exit:
    return hr;
}

HRESULT
LldbDebuggerServices::GetTypeId(
    ULONG moduleIndex,
    PCSTR typeName,
    PULONG64 typeId)
{
    HRESULT hr = S_OK;

    lldb::SBTarget target;
    lldb::SBModule module;
    lldb::SBTypeList typeList;
    lldb::SBType type;

    if (typeId == nullptr)
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    *typeId = -1;

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    module = target.GetModuleAtIndex(moduleIndex);
    if (!module.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    type = module.FindFirstType(typeName);
    if (!type.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }

exit:
    return hr;
}

HRESULT
LldbDebuggerServices::GetFieldOffset(
    ULONG moduleIndex,
    PCSTR typeName,
    ULONG64 typeId,     // unused on lldb
    PCSTR fieldName,
    PULONG offset)
{
    HRESULT hr = S_OK;

    lldb::SBTarget target;
    lldb::SBModule module;
    lldb::SBTypeList typeList;
    lldb::SBType type;
    lldb::SBTypeMember field;
    lldb::SBTypeMember baseClassTypeMember;
    lldb::SBType baseClass;
    std::vector<lldb::SBType> baseClassTypes;

    if (offset == nullptr)
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    *offset = -1;

    target = m_debugger.GetSelectedTarget();
    if (!target.IsValid())
    {
        hr = E_FAIL;
        goto exit;
    }

    module = target.GetModuleAtIndex(moduleIndex);
    if (!module.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    type = module.FindFirstType(typeName);
    if (!type.IsValid())
    {
        hr = E_INVALIDARG;
        goto exit;
    }

    // lldb only returns the information about the specific class you requested, not any base
    // classes. So we have to do a DFS to find the field we care about.
    baseClassTypes.push_back(type);
    while (baseClassTypes.size() > 0)
    {
        type = baseClassTypes.back();
        baseClassTypes.pop_back();

        for (int fieldIndex = 0; fieldIndex < type.GetNumberOfFields(); ++fieldIndex)
        {
            field = type.GetFieldAtIndex(fieldIndex);
            if (strcmp(fieldName, field.GetName()) == 0)
            {
                *offset = field.GetOffsetInBytes();
                goto exit;
            }
        }

        for (int baseClassIndex = 0; baseClassIndex < type.GetNumberOfDirectBaseClasses(); ++baseClassIndex)
        {
            baseClass = type.GetDirectBaseClassAtIndex(baseClassIndex).GetType();
            baseClassTypes.push_back(baseClass);
        }
    }

    hr = E_INVALIDARG;

exit:
    return hr;
}

ULONG
LldbDebuggerServices::GetOutputWidth()
{
    return m_debugger.GetTerminalWidth();
}

HRESULT
LldbDebuggerServices::SupportsDml(PULONG supported)
{
    supported = 0;
    return S_OK;
}

void
LldbDebuggerServices::OutputDmlString(
    ULONG mask,
    PCSTR str)
{
    OutputString(mask, str);
}

void
LldbDebuggerServices::FlushCheck()
{
    // The infrastructure expects a target to only be created if there is a valid process.
    lldb::SBProcess process = GetCurrentProcess();
    if (process.IsValid())
    {
        InitializeThreadInfo(process);

        // Has the process changed since the last commmand?
        Extensions::GetInstance()->UpdateTarget(GetProcessId(process));

        // Has the target "moved" (been continued) since the last command? Flush the target.
        uint32_t stopId = process.GetStopID();
        if (stopId != m_currentStopId)
        {
            m_currentStopId = stopId;
            Extensions::GetInstance()->FlushTarget();
        }
    }
    else
    {
        Extensions::GetInstance()->DestroyTarget();
        m_threadInfoInitialized = false;
        m_processId = 0;
    }
}

HRESULT
LldbDebuggerServices::ExecuteHostCommand(
    PCSTR commandLine,
    PEXECUTE_COMMAND_OUTPUT_CALLBACK callback)
{
    return Execute(DEBUG_OUTCTL_THIS_CLIENT, commandLine, DEBUG_EXECUTE_NO_REPEAT);
}

HRESULT
LldbDebuggerServices::GetDacSignatureVerificationSettings(
    BOOL* dacSignatureVerificationEnabled)
{
    if (dacSignatureVerificationEnabled == nullptr)
    {
        return E_INVALIDARG;
    }
    *dacSignatureVerificationEnabled = FALSE;
    return S_OK;
}

//----------------------------------------------------------------------------
// Helper functions
//----------------------------------------------------------------------------

void
LldbDebuggerServices::InitializeThreadInfo(lldb::SBProcess process)
{
#ifdef __APPLE__
    if (m_threadInfoInitialized)
    {
        return;
    }
    m_threadInfoInitialized = true;

    // Only attempt to read the special thread info block if MacOS core dump
    const char* pluginName = process.GetPluginName();
    if (strcmp(pluginName, "mach-o-core") != 0)
    {
        return;
    }
    SpecialThreadInfoHeader header;
    lldb::SBError error;
    uint64_t threadInfoAddress = SpecialThreadInfoAddress;
    size_t read = process.ReadMemory(threadInfoAddress, &header, sizeof(SpecialThreadInfoHeader), error);
    if ((error.Fail() || read != sizeof(header) ||
         strncmp(header.signature, SPECIAL_THREADINFO_SIGNATURE, sizeof(SPECIAL_THREADINFO_SIGNATURE)) != 0)
        && SpecialThreadInfoAddress != SpecialThreadInfoLegacyAddress)
    {
        // Fall back to the legacy address for dumps produced by older createdump binaries.
        error.Clear();
        threadInfoAddress = SpecialThreadInfoLegacyAddress;
        read = process.ReadMemory(threadInfoAddress, &header, sizeof(SpecialThreadInfoHeader), error);
    }
    if (error.Fail() || read != sizeof(header))
    {
        return;
    }
    if (strncmp(header.signature, SPECIAL_THREADINFO_SIGNATURE, sizeof(SPECIAL_THREADINFO_SIGNATURE)) != 0)
    {
        Output(DEBUG_OUTPUT_WARNING, "Special thread info signature invalid\n");
        return;
    }
    uint32_t number = process.GetNumThreads();
    if (number != header.numThreads)
    {
        Output(DEBUG_OUTPUT_WARNING, "Special thread info number of threads mismatched - lldb: %d header: %d\n", number, header.numThreads);
        return;
    }
    m_processId = header.pid;
    m_threadInfos.clear();

    uint64_t address = threadInfoAddress + sizeof(header);
    for (int index = 0; index < number; index++)
    {
        SpecialThreadInfoEntry entry;
        read = process.ReadMemory(address, &entry, sizeof(SpecialThreadInfoEntry), error);
        if (error.Fail() || read != sizeof(entry)) {
            Output(DEBUG_OUTPUT_WARNING, "Special thread info entry %d read failed\n", index);
            break;
        }
        m_threadInfos.push_back(entry);
        address += sizeof(SpecialThreadInfoEntry);

        // Validate that the thread stack pointer matches the thread info's.
        lldb::SBThread thread = process.GetThreadAtIndex(index);
        if (thread.IsValid())
        {
            lldb::SBFrame frame = thread.GetFrameAtIndex(0);
            if (frame.IsValid())
            {
                if (frame.GetSP() != entry.sp)
                {
                    Output(DEBUG_OUTPUT_WARNING, "Special thread info SP (%p) doesn't match %p\n", (void*)entry.sp, (void*)frame.GetSP());
                }
            }
            else
            {
                Output(DEBUG_OUTPUT_WARNING, "Invalid stack frame for thread %d\n", index);
            }
        }
        else
        {
            Output(DEBUG_OUTPUT_WARNING, "Invalid thread %d\n", index);
        }
    }
#endif
}

lldb::SBThread
LldbDebuggerServices::GetThreadBySystemId(
    ULONG sysId)
{
    lldb::SBProcess process;
    lldb::SBThread thread;

    if (sysId == 0)
    {
        goto exit;
    }

    process = GetCurrentProcess();
    if (!process.IsValid())
    {
        goto exit;
    }

    for (int index = 0; index < process.GetNumThreads(); index++)
    {
        if (m_threadInfos.size() <= index)
        {
            break;
        }
        if (sysId == m_threadInfos[index].tid)
        {
            thread = process.GetThreadAtIndex(index);
            goto exit;
        }
    }

    thread = process.GetThreadByID(sysId);

exit:
    return thread;
}

void
LldbDebuggerServices::AddThreadInfoEntry(uint32_t tid, uint32_t index)
{
    // Make sure there is room in the thread infos vector
    if (m_threadInfos.empty())
    {
        uint32_t number;
        GetNumberThreads(&number);
        m_threadInfos.assign(number, SpecialThreadInfoEntry{ 0, 0 });
    }
    m_threadInfos[index - 1] = SpecialThreadInfoEntry{ tid, 0 };
}

uint32_t
LldbDebuggerServices::GetProcessId(lldb::SBProcess process)
{
    return m_processId != 0 ? m_processId : process.GetProcessID();
}

HRESULT
LldbDebuggerServices::GetThreadId(lldb::SBThread thread, PULONG threadId)
{
    if (threadId == nullptr)
    {
        return E_INVALIDARG;
    }

    uint32_t index = thread.GetIndexID() - 1;
    ULONG id;
    if (m_threadInfos.size() > index && m_threadInfos[index].tid != 0)
    {
        id = m_threadInfos[index].tid;
    }
    else
    {
        lldb::tid_t lldbId = thread.GetThreadID();
        if (lldbId == LLDB_INVALID_THREAD_ID || lldbId > UINT32_MAX)
        {
            *threadId = 0;
            return E_UNEXPECTED;
        }
        id = static_cast<ULONG>(lldbId);
    }
    if (id == 0 || id == UINT32_MAX)
    {
        *threadId = 0;
        return E_UNEXPECTED;
    }
    *threadId = id;
    return S_OK;
}

lldb::SBProcess
LldbDebuggerServices::GetCurrentProcess()
{
    lldb::SBProcess process;

    if (m_currentProcess == nullptr)
    {
        lldb::SBTarget target = m_debugger.GetSelectedTarget();
        if (target.IsValid())
        {
            process = target.GetProcess();
        }
    }
    else
    {
        process = *m_currentProcess;
    }

    return process;
}

lldb::SBThread
LldbDebuggerServices::GetCurrentThread()
{
    lldb::SBThread thread;

    if (m_currentThread == nullptr)
    {
        lldb::SBProcess process = GetCurrentProcess();
        if (process.IsValid())
        {
            thread = process.GetSelectedThread();
        }
    }
    else
    {
        thread = *m_currentThread;
    }

    return thread;
}

lldb::SBFrame
LldbDebuggerServices::GetCurrentFrame()
{
    lldb::SBFrame frame;

    lldb::SBThread thread = GetCurrentThread();
    if (thread.IsValid())
    {
        frame = thread.GetSelectedFrame();
    }

    return frame;
}

void
DummyFunction()
{
}

PCSTR
LldbDebuggerServices::GetPluginModuleDirectory()
{
    if (g_pluginModuleDirectory == nullptr)
    {
        Dl_info info;
        if (dladdr((void *)&DummyFunction, &info) != 0)
        {
            std::string path(info.dli_fname);

            // Parse off the module name to get just the path
            size_t lastSlash = path.rfind('/');
            if (lastSlash != std::string::npos)
            {
                path.erase(lastSlash);
                path.append("/");
                g_pluginModuleDirectory = strdup(path.c_str());
            }
        }
    }
    return g_pluginModuleDirectory;
}

bool
LldbDebuggerServices::GetVersionStringFromSection(lldb::SBTarget& target, lldb::SBSection& section, char* versionBuffer)
{
    if (section.IsValid())
    {
        lldb::SectionType sectionType = section.GetSectionType();

        if (sectionType == lldb::eSectionTypeContainer)
        {
            int numSubSections = section.GetNumSubSections();
            for (int subsi = 0; subsi < numSubSections; subsi++)
            {
                lldb::SBSection subSection = section.GetSubSectionAtIndex(subsi);
                if (GetVersionStringFromSection(target, subSection, versionBuffer)) {
                    return true;
                }
            }
        }
        else if (sectionType == lldb::eSectionTypeData)
        {
            lldb::addr_t address = section.GetLoadAddress(target);
            if (address != LLDB_INVALID_ADDRESS)
            {
#if !defined(__APPLE__)
                address -= section.GetFileOffset();
#endif
                uint32_t size = section.GetByteSize();
                if (SearchVersionString(address, size, versionBuffer, VersionBufferSize)) {
                    return true;
                }
            }
        }
    }
    return false;
}

#define VersionLength 12
static const char* g_versionString = "@(#)Version ";

bool
LldbDebuggerServices::SearchVersionString(
    uint64_t address,
    int32_t size,
    char* versionBuffer,
    int versionBufferSize)
{
    BYTE buffer[VersionLength];
    ULONG cbBytesRead;
    bool result;

    ClearCache();

    while (size > 0)
    {
        result = ReadVirtualCache(address, buffer, VersionLength, &cbBytesRead);
        if (result && cbBytesRead >= VersionLength)
        {
            if (memcmp(buffer, g_versionString, VersionLength) == 0)
            {
                for (int i = 0; i < versionBufferSize; i++)
                {
                    // Now read the version string a char/byte at a time
                    result = ReadVirtualCache(address, &versionBuffer[i], 1, &cbBytesRead);

                    // Return not found if there are any failures or problems while reading the version string.
                    if (!result || cbBytesRead < 1 || size <= 0) {
                        break;
                    }
                    // Found the end of the string
                    if (versionBuffer[i] == '\0') {
                        return true;
                    }
                    address++;
                    size--;
                }
                // Return not found if overflowed the versionBuffer (not finding a null).
                break;
            }
            address++;
            size--;
        }
        else
        {
            address += VersionLength;
            size -= VersionLength;
        }
    }

    return false;
}

bool
LldbDebuggerServices::ReadVirtualCache(ULONG64 address, PVOID buffer, ULONG bufferSize, PULONG pcbBytesRead)
{
    if (bufferSize == 0)
    {
        return true;
    }

    if (bufferSize > CACHE_SIZE)
    {
        // Don't even try with the cache
        return ReadVirtual(address, buffer, bufferSize, pcbBytesRead) == S_OK;
    }

    if (!m_cacheValid || (address < m_startCache) || (address > (m_startCache + m_cacheSize - bufferSize)))
    {
        ULONG cbBytesRead = 0;

        m_cacheValid = false;
        m_startCache = address;

        // Avoid an int overflow
        if (m_startCache + CACHE_SIZE < m_startCache)
            m_startCache = (ULONG64)(-CACHE_SIZE);

        HRESULT hr = ReadVirtual(m_startCache, m_cache, CACHE_SIZE, &cbBytesRead);
        if (hr != S_OK)
        {
            return false;
        }

        m_cacheSize = cbBytesRead;
        m_cacheValid = true;
    }

    // If the address is within the cache, copy the cached memory to the input buffer
    LONG_PTR cacheOffset = address - m_startCache;
    if (cacheOffset >= 0 && cacheOffset < CACHE_SIZE)
    {
        int size = std::min(bufferSize, m_cacheSize);
        memcpy(buffer, (LPVOID)(m_cache + cacheOffset), size);

        if (pcbBytesRead != NULL)
        {
            *pcbBytesRead = size;
        }
    }
    else
    {
        return false;
    }

    return true;
}

lldb::SBCommand
LldbDebuggerServices::AddCommand(
    const char* name,
    lldb::SBCommandPluginInterface* impl,
    const char* help)
{
    lldb::SBCommand command = m_interpreter.AddCommand(name, impl, help);
    if (command.IsValid())
    {
        m_commands.insert(name);
    }
    return command;
}

void
LldbDebuggerServices::AddManagedCommand(
    const char* name,
    const char* help)
{
    HRESULT hr = AddCommand(name, help, nullptr, 0);
    if (FAILED(hr))
    {
        Output(DEBUG_OUTPUT_ERROR, "AddManagedCommand FAILED %08x\n", hr);
    }
}

bool
LldbDebuggerServices::ExecuteCommand(
    const char* commandName,
    char** arguments,
    lldb::SBCommandReturnObject &result)
{
    CurrentResultScope resultScope(this, &result);

    // Build all the possible arguments into a string
    std::string commandArguments;
    if (arguments != nullptr)
    {
        for (const char* arg = *arguments; arg != nullptr; arg = *(++arguments))
        {
            commandArguments.append(arg);
            commandArguments.append(" ");
        }
    }
    // Load and initialize the managed extensions and commands before we check the m_commands list.
    ILldbHostServices* hostservices = GetHostServices();

    // If the command is a native SOS or managed extension command execute it through the lldb command added.
    if (m_commands.find(commandName) != m_commands.end())
    {
        std::string commandLine;
        commandLine.append(commandName);
        if (!commandArguments.empty())
        {
            commandLine.append(" ");
            commandLine.append(commandArguments);
        }
        lldb::ReturnStatus status = m_interpreter.HandleCommand(commandLine.c_str(), result);
        result.SetStatus(status);
        return true;
    }

    // Fallback to dispatch it as a managed command for those commands that couldn't be added
    // directly to the lldb interpreter because of existing commands or aliases.
    if (hostservices != nullptr)
    {
        g_services->FlushCheck();
        HRESULT hr = hostservices->DispatchCommand(commandName, commandArguments.c_str());
        result.SetStatus(hr == S_OK ? lldb::eReturnStatusSuccessFinishResult : lldb::eReturnStatusFailed);
        return true;
    }

    // Command not found; attempt dispatch to native SOS module
    return false;
}

HRESULT
LldbDebuggerServices::InternalOutputVaList(
    ULONG mask,
    PCSTR format,
    va_list args)
{
    HRESULT result = S_OK;
    char str[1024];

    // Try and format our string into a fixed buffer first and see if it fits
    size_t length = ::vsnprintf(str, sizeof(str), format, args);
    if (length < sizeof(str))
    {
        OutputString(mask, str);
    }
    else
    {
        // Our stack buffer wasn't big enough to contain the entire formatted
        // string, so lets let vasprintf create the string for us!
        char *str_ptr = nullptr;
        length = ::vasprintf(&str_ptr, format, args);
        if (str_ptr)
        {
            OutputString(mask, str_ptr);
            ::free (str_ptr);
        }
        else
        {
            result = E_FAIL;
        }
    }
    return result;
}
