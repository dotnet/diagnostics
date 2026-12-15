// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Diagnostics.Clrma.Interop;
using Microsoft.Diagnostics.DebugServices;
using SOS.Hosting;

namespace Microsoft.Diagnostics.Clrma.Commands;

[Command(Name = "clrma", Hidden = true, Help = "Diagnostic that drives the CLRMA provider used by Watson/!analyze and prints the managed thread and exception analysis.")]
public sealed partial class ClrmaCommand(IServiceProvider services, IHost host, IMemoryService memory) : CommandBase(services)
{
    [Option<string>(Name = "--thread", Aliases = ["-t"], Help = "OS thread ID (hex) to inspect; defaults to the current thread.")]
    public string? ThreadId { get; set; }

    public override unsafe void Invoke()
    {
        uint osThreadId = 0;
        if (!string.IsNullOrEmpty(ThreadId))
        {
            string raw = ThreadId.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? ThreadId[2..] : ThreadId;
            if (!uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out osThreadId))
            {
                throw new DiagnosticsException($"Invalid thread ID '{ThreadId}'.");
            }
        }

        void* comPtr = null;
        int hr = CreateClrmaComInstance(&comPtr);
        if (hr < 0 || comPtr is null)
        {
            Console.WriteLineError($"CLRMACreateInstance FAILED {hr:x8}");
            return;
        }

        ICLRManagedAnalysis? managedAnalysis = null;
        try
        {
            // UniqueComInterfaceMarshaller creates a real COM proxy (no Unwrap), exercising the actual COM vtable + BSTR marshalling.
            managedAnalysis = UniqueComInterfaceMarshaller<ICLRManagedAnalysis>.ConvertToManaged(comPtr);
            if (managedAnalysis is null)
            {
                Console.WriteLineError("CLRMACreateInstance returned an invalid COM pointer.");
                return;
            }

            hr = managedAnalysis.AssociateClient(0);
            if (hr < 0)
            {
                Console.WriteLineError($"No managed analysis provider available (AssociateClient FAILED {hr:x8}).");
                Console.WriteLineError("Use 'clrmaconfig' to check the enabled CLRMA providers.");
                return;
            }

            if (managedAnalysis.GetProviderName(out string? providerName) == 0 && providerName is not null)
            {
                WriteLine($"Managed analysis provider: {providerName}");
            }

            if (osThreadId == 0)
            {
                IContextService? context = Services.GetService<IContextService>();
                IThread? current = context?.GetCurrentThread();
                if (current is not null)
                {
                    osThreadId = current.ThreadId;
                }
            }

            hr = managedAnalysis.GetThread(osThreadId, out ICLRMAClrThread? thread);
            if (hr < 0 || thread is null)
            {
                WriteLine($"Thread {osThreadId:x4} is not a managed thread or has no managed analysis ({hr:x8}).");
                return;
            }

            if (thread.GetOSThreadId(out uint reportedThreadId) != 0)
            {
                reportedThreadId = osThreadId;
            }
            WriteLine($"OSThreadId: {reportedThreadId:x4}");

            WriteLine("Managed stack trace:");
            PrintThreadFrames(thread, "    ");

            if (thread.GetCurrentException(out ICLRMAClrException? currentException) == 0 && currentException is not null)
            {
                WriteLine("Current exception:");
                PrintException(currentException, 0);
            }
            else
            {
                WriteLine("Current exception: <none>");
            }

            if (thread.GetNestedExceptionCount(out ushort nestedCount) == 0 && nestedCount > 0)
            {
                for (ushort i = 0; i < nestedCount; i++)
                {
                    Console.CancellationToken.ThrowIfCancellationRequested();
                    if (thread.NestedException(i, out ICLRMAClrException? nested) == 0 && nested is not null)
                    {
                        WriteLine($"Nested exception #{i}:");
                        PrintException(nested, 0);
                    }
                }
            }
        }
        finally
        {
            if ((object?)managedAnalysis is ComObject proxy)
            {
                ComWrapper.FinalReleaseUniqueProxy(proxy);
            }
            ComInterfaceMarshaller<ICLRManagedAnalysis>.Free(comPtr);
        }
    }

    private void PrintThreadFrames(ICLRMAClrThread thread, string indent)
    {
        if (thread.GetFrameCount(out uint count) != 0 || count == 0)
        {
            WriteLine($"{indent}<no managed frames>");
            return;
        }
        for (uint i = 0; i < count; i++)
        {
            Console.CancellationToken.ThrowIfCancellationRequested();
            if (thread.Frame(i, out ulong ip, out ulong sp, out string? mod, out string? fn, out ulong disp) == 0)
            {
                WriteLine($"{indent}{FormatPointer(sp)} {FormatPointer(ip)} {mod ?? "<unknown_module>"}!{fn ?? "<unknown_function>"}+0x{disp:x}");
            }
        }
    }

    private void PrintException(ICLRMAClrException exception, int nestingLevel)
    {
        string indent = new(' ', (Math.Clamp(nestingLevel, 0, 3) + 1) * 4);

        exception.GetAddress(out ulong address);
        exception.GetHResult(out int hresult);
        exception.GetType(out string? type);
        exception.GetMessage(out string? message);

        WriteLine($"{indent}Exception object: {FormatPointer(address)}");
        WriteLine($"{indent}Exception type:   {type ?? "<Unknown>"}");
        WriteLine($"{indent}Message:          {message ?? "<none>"}");
        WriteLine($"{indent}HResult:          {unchecked((uint)hresult):x8}");
        WriteLine($"{indent}StackTrace (generated):");

        if (exception.GetFrameCount(out uint count) == 0 && count > 0)
        {
            for (uint i = 0; i < count; i++)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                if (exception.Frame(i, out ulong ip, out ulong sp, out string? mod, out string? fn, out ulong disp) == 0)
                {
                    WriteLine($"{indent}{FormatPointer(sp)} {FormatPointer(ip)} {mod ?? "<unknown_module>"}!{fn ?? "<unknown_function>"}+0x{disp:x}");
                }
            }
        }
        else
        {
            WriteLine($"{indent}<no managed frames>");
        }

        if (exception.GetInnerExceptionCount(out ushort innerCount) == 0 && innerCount > 0)
        {
            for (ushort i = 0; i < innerCount; i++)
            {
                Console.CancellationToken.ThrowIfCancellationRequested();
                if (exception.InnerException(i, out ICLRMAClrException? inner) == 0 && inner is not null)
                {
                    WriteLine($"{indent}InnerException:");
                    PrintException(inner, nestingLevel + 1);
                }
            }
        }
    }

    private string FormatPointer(ulong value) =>
        memory.PointerSize == 8 ? $"{value:X16}" : $"{unchecked((uint)value):X8}";

    private unsafe int CreateClrmaComInstance(void** ppClrma)
    {
        // When hosted under sos.dll on Windows, invoke the exact hosting sos.dll!CLRMACreateInstance export
        // so !clrma exercises the full native export forwarding chain used by WinDbg !analyze and Watson.
        SOSLibrary.ISOSModule? sosModule = Services.GetService<SOSLibrary.ISOSModule>();
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
            sosModule is not null &&
            sosModule.SOSHandle != IntPtr.Zero &&
            NativeLibrary.TryGetExport(sosModule.SOSHandle, "CLRMACreateInstance", out nint export))
        {
            return ((delegate* unmanaged[Stdcall]<void**, int>)export)(ppClrma);
        }

        ClrmaManagedAnalysis instance = new(host);
        *ppClrma = ComInterfaceMarshaller<ICLRManagedAnalysis>.ConvertToUnmanaged(instance);
        return *ppClrma is not null ? 0 : unchecked((int)0x80004005);
    }
}
