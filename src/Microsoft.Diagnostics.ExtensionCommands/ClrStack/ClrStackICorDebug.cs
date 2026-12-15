// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Diagnostics.DataContractReader.Contracts;
using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.CorDebug;
using Microsoft.Diagnostics.DebugServices.Interop;
using Microsoft.Diagnostics.DebugServices.Interop.ClrData;
using static Microsoft.Diagnostics.ExtensionCommands.DacCommandHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal sealed class ClrStackICorDebug(
        IServiceProvider services,
        IConsoleService console,
        RuntimeWrapper runtime,
        ITarget target,
        IMemoryService memory,
        IThreadService threads,
        ISymbolService symbols,
        bool dml,
        bool showParams,
        bool showLocals,
        string? varToExpand,
        int onlyShowFrame)
    {
        private const int CorDbgSAtEndOfStack = 0x00131324;
        private const int MaxInternalFrames = 1000;

        private readonly Dictionary<ulong, ISymbolFile?> _symbolCache = new();

        public unsafe void WriteStack(uint threadId, int contextSize, uint contextFlags, uint frameCount)
        {
            if (runtime.GetCorDebugProcess(out ICorDebugProcess process) < 0 || process is null)
            {
                string prefix = target.Host.HostType == HostType.DbgEng ? "!" : "";
                console.WriteLine();
                console.WriteLine($"{prefix}clrstack -i is unsupported on this target.");
                console.WriteLine("The ICorDebug interface cannot be constructed.");
                console.WriteLine();
                return;
            }

            console.WriteLine();
            console.WriteLine();
            console.WriteLine();
            console.WriteLine("Dumping managed stack and managed variables using ICorDebug.");
            console.WriteLine("=============================================================================");

            if (process.GetThread(threadId, out ICorDebugThread thread) < 0 ||
                thread is not ICorDebugThread3 thread3 ||
                thread3.CreateStackWalk(out ICorDebugStackWalk walk) < 0 ||
                walk is null)
            {
                return;
            }

            List<ICorDebugInternalFrame2> internalFrames = thread3.GetActiveInternalFrames(MaxInternalFrames);
            int internalFrameIndex = 0;

            int width = memory.PointerSize * 2;
            console.WriteLine($"{"Child SP".PadRight(width)} {"IP".PadRight(width)} Call Site");

            // DT_CONTEXT on x64 requires 16-byte alignment (e.g., movaps in libmscordbi.so on Linux x64).
            void* alignedContext = NativeMemory.AlignedAlloc((nuint)contextSize, 16);
            Span<byte> context = new(alignedContext, contextSize);
            context.Clear();
            int currentFrame = -1;
            uint printedFrames = 0;

            try
            {
                for (int status = 0; ; status = walk.Next())
                {
                    if (frameCount != 0 && printedFrames >= frameCount)
                    {
                        break;
                    }

                    currentFrame++;
                    printedFrames++;

                    if (status == CorDbgSAtEndOfStack)
                    {
                        console.WriteLine("Stack walk complete.");
                        break;
                    }
                    if (status < 0)
                    {
                        break;
                    }

                    console.CancellationToken.ThrowIfCancellationRequested();

                    int contextHr = walk.GetContext(contextFlags, context, out _);
                    if (contextHr != 0)
                    {
                        if (contextHr < 0)
                        {
                            console.WriteLine($"GetFrameContext failed: {contextHr:x}");
                        }
                        break;
                    }

                    threads.TryGetRegisterValue(context, threads.StackPointerIndex, out ulong sp);
                    threads.TryGetRegisterValue(context, threads.InstructionPointerIndex, out ulong ip);

                    int frameHr = walk.GetFrame(out ICorDebugFrame frame);
                    if (frameHr < 0)
                    {
                        break;
                    }
                    if (frameHr == 1 || frame is null)
                    {
                        WritePointerAndIp(sp, ip);
                        console.WriteLine("[NativeStackFrame]");
                        continue;
                    }

                    PrintPrecedingInternalFrames(internalFrames, ref internalFrameIndex, frame, ref printedFrames, frameCount);
                    if (frameCount != 0 && printedFrames > frameCount)
                    {
                        break;
                    }

                    WritePointerAndIp(sp, ip);

                    bool keepWalking = true;
                    switch (frame)
                    {
                        case ICorDebugRuntimeUnwindableFrame:
                            console.WriteLine("[RuntimeUnwindableFrame]");
                            break;

                        case ICorDebugILFrame ilFrame:
                            keepWalking = WriteILFrame(ilFrame, currentFrame);
                            break;

                        default:
                            Debug.Fail($"Unexpected ICorDebugFrame at SP={FormatAddress(sp)}, IP={FormatDacAddress(ip, memory.PointerSize, upperCase: false)}.");
                            console.WriteLine("[Unknown frame]");
                            break;
                    }

                    if (!keepWalking)
                    {
                        break;
                    }
                }
            }
            finally
            {
                NativeMemory.AlignedFree(alignedContext);
                foreach (ISymbolFile? pdb in _symbolCache.Values)
                {
                    (pdb as IDisposable)?.Dispose();
                }
                _symbolCache.Clear();
            }

            console.WriteLine("=============================================================================");
        }

        private bool WriteILFrame(ICorDebugILFrame ilFrame, int currentFrame)
        {
            if (ilFrame.GetFunction(out ICorDebugFunction function) < 0 || function is null)
            {
                console.WriteLine("[IL Stub or LCG]");
                return true;
            }

            if (function.GetClass(out ICorDebugClass cls) < 0 || cls is null ||
                function.GetModule(out ICorDebugModule module) < 0 || module is null ||
                function.GetToken(out uint methodDef) < 0)
            {
                return false;
            }

            string moduleName = module.GetName();
            IMetaDataImport metadata = module.GetMetaDataImport();
            if (metadata is null || cls.GetToken(out _) < 0)
            {
                return false;
            }

            string functionName = GetMethodName(methodDef, metadata);
            WriteManagedVar("-a", currentFrame, functionName);
            console.WriteLine($" ({moduleName})");

            if ((showParams || showLocals) && (onlyShowFrame == -1 || currentFrame == onlyShowFrame))
            {
                PrintParameters(metadata, methodDef, ilFrame, module, currentFrame);
            }

            return true;
        }

        private void PrintPrecedingInternalFrames(
            List<ICorDebugInternalFrame2> internalFrames,
            ref int index,
            ICorDebugFrame frame,
            ref uint printedFrames,
            uint maxFrames)
        {
            for (; index < internalFrames.Count; index++)
            {
                if (maxFrames != 0 && printedFrames > maxFrames)
                {
                    return;
                }

                ICorDebugInternalFrame2 internalFrame2 = internalFrames[index];
                if (internalFrame2.IsCloserToLeaf(frame, out int isCloser) < 0 || isCloser == 0)
                {
                    return;
                }

                if (internalFrame2.GetAddress(out ulong address) < 0 ||
                    internalFrame2 is not ICorDebugInternalFrame internalFrame ||
                    internalFrame.GetFrameType(out CorDebugInternalFrameType frameType) < 0)
                {
                    return;
                }

                string label = GetInternalFrameLabel(frameType);
                string addrText = FormatAddress(address);
                console.Write($"{addrText} (null) ");
                console.WriteLine($"[{label}: {addrText}]");
                printedFrames++;
            }
        }

        private static string GetInternalFrameLabel(CorDebugInternalFrameType frameType) => frameType switch
        {
            CorDebugInternalFrameType.STUBFRAME_M2U => "Managed to Unmanaged transition",
            CorDebugInternalFrameType.STUBFRAME_U2M => "Unmanaged to Managed transition",
            CorDebugInternalFrameType.STUBFRAME_APPDOMAIN_TRANSITION => "AppDomain transition",
            CorDebugInternalFrameType.STUBFRAME_LIGHTWEIGHT_FUNCTION => "Lightweight function",
            CorDebugInternalFrameType.STUBFRAME_FUNC_EVAL => "Function evaluation",
            CorDebugInternalFrameType.STUBFRAME_INTERNALCALL => "Internal call",
            CorDebugInternalFrameType.STUBFRAME_CLASS_INIT => "Class initialization",
            CorDebugInternalFrameType.STUBFRAME_EXCEPTION => "Exception",
            CorDebugInternalFrameType.STUBFRAME_SECURITY => "Security",
            CorDebugInternalFrameType.STUBFRAME_JIT_COMPILATION => "JIT Compilation",
            _ => "Unknown internal frame.",
        };

        private void PrintParameters(
            IMetaDataImport metadata,
            uint methodDef,
            ICorDebugILFrame ilFrame,
            ICorDebugModule module,
            int currentFrame)
        {
            if (ilFrame.EnumerateArguments(out ICorDebugValueEnum paramEnum) < 0 ||
                paramEnum is null ||
                paramEnum.GetCount(out uint paramCount) < 0)
            {
                return;
            }

            if (showParams)
            {
                if (paramCount > 0)
                {
                    if (!metadata.TryGetMethodAttributes(methodDef, out MethodAttributes methodAttr))
                    {
                        return;
                    }

                    console.WriteLine();
                    console.WriteLine("PARAMETERS:");
                    for (uint i = 0; i < paramCount; i++)
                    {
                        string paramName = metadata.GetParameterName(methodDef, methodAttr, i);

                        int hr = paramEnum.Next(out ICorDebugValue value);
                        if (hr < 0)
                        {
                            console.WriteLine($"  + (Error 0x{hr:x} retrieving parameter '{paramName}')");
                            continue;
                        }
                        if (hr == 1 || value is null)
                        {
                            break;
                        }

                        string typeName = GetTypeOfValue(value);
                        console.Write($"  + {typeName} ");
                        WriteManagedVar(paramName, currentFrame, paramName);

                        if (value.IsNullReference())
                        {
                            console.WriteLine(" = null");
                            continue;
                        }

                        int printHr = PrintValue(value, ilFrame, 0, paramName, currentFrame);
                        if (printHr != 0)
                        {
                            console.WriteLine($"  + (Error 0x{printHr:x} printing parameter {i})");
                        }
                    }
                }
                else
                {
                    console.WriteLine();
                    console.WriteLine("PARAMETERS: (none)");
                }
            }

            if (ilFrame.EnumerateLocalVariables(out ICorDebugValueEnum localsEnum) < 0 ||
                localsEnum is null ||
                localsEnum.GetCount(out uint localCount) < 0)
            {
                return;
            }

            if (showLocals)
            {
                if (localCount > 0)
                {
                    ISymbolFile? symbolFile = OpenModuleSymbols(module, metadata);

                    console.WriteLine();
                    console.WriteLine("LOCALS:");
                    for (uint i = 0; i < localCount; i++)
                    {
                        string? localName = null;
                        ICorDebugValue value;
                        int hr;
                        if (symbolFile is not null)
                        {
                            if (symbolFile.GetLocalVariableByIndex((int)methodDef, (int)i, out string symName) && !string.IsNullOrEmpty(symName))
                            {
                                localName = symName;
                            }
                            hr = ilFrame.GetLocalVariable(i, out value);
                        }
                        else
                        {
                            hr = localsEnum.Next(out value);
                        }

                        localName ??= $"local_{i}";

                        if (hr < 0 || value is null)
                        {
                            console.WriteLine($"  + (Error 0x{(hr < 0 ? hr : unchecked((int)0x80004005)):x} retrieving local variable '{localName}')");
                            continue;
                        }
                        if (hr == 1)
                        {
                            break;
                        }

                        string typeName = GetTypeOfValue(value);
                        console.Write($"  + {typeName} ");
                        WriteManagedVar(localName, currentFrame, localName);

                        if (value.IsNullReference())
                        {
                            console.WriteLine(" = null");
                            continue;
                        }

                        int printHr = PrintValue(value, ilFrame, 0, localName, currentFrame);
                        if (printHr != 0)
                        {
                            console.WriteLine($"  + (Error 0x{printHr:x} printing local variable {i})");
                        }
                    }
                }
                else
                {
                    console.WriteLine();
                    console.WriteLine("LOCALS: (none)");
                }
            }

            if (showParams || showLocals)
            {
                console.WriteLine();
            }
        }

        private int PrintValue(
            ICorDebugValue inputValue,
            ICorDebugILFrame ilFrame,
            int indent,
            string currentExpansion,
            int currentFrame)
        {
            int hr = inputValue.DereferenceAndUnbox(out ICorDebugValue? value, out bool isNull);
            if (hr < 0)
            {
                return hr;
            }
            if (isNull || value is null)
            {
                console.WriteLine(" = null");
                return 0;
            }

            if ((hr = value.GetSize(out uint size)) < 0 || (hr = value.GetType(out CorElementType elemType)) < 0)
            {
                return hr;
            }

            if (elemType == CorElementType.String)
            {
                return PrintStringValue(value);
            }

            if (elemType == CorElementType.SzArray)
            {
                return PrintSzArrayValue(value, ilFrame, indent, currentExpansion, currentFrame);
            }

            if (value is not ICorDebugGenericValue genericValue)
            {
                return HResult.E_NOINTERFACE;
            }

            byte[] raw = new byte[Math.Max(size, 8u)];
            if ((hr = genericValue.GetValue(raw)) < 0)
            {
                return hr;
            }

            if (IsEnum(value))
            {
                hr = PrintEnumValue(value, raw);
                console.WriteLine();
                return hr;
            }

            switch (elemType)
            {
                case CorElementType.Ptr:
                    console.WriteLine("  = <pointer>");
                    break;

                case CorElementType.FnPtr:
                    ulong fnAddr = 0;
                    if (value is ICorDebugReferenceValue refVal)
                    {
                        refVal.GetValue(out fnAddr);
                    }
                    console.WriteLine($"  = <function pointer 0x{fnAddr:x}>");
                    break;

                case CorElementType.ValueType:
                case CorElementType.Class:
                    if (value.GetAddress(out ulong addr) >= 0)
                    {
                        console.WriteLine($" @ 0x{addr:x}");
                    }
                    else
                    {
                        console.WriteLine();
                    }
                    ProcessFields(value, null, ilFrame, indent + 1, currentExpansion, currentFrame);
                    break;

                case CorElementType.Boolean:
                    console.WriteLine($"  = {(raw[0] == 0 ? "false" : "true")}");
                    break;

                case CorElementType.Char:
                    console.WriteLine($"  = '{BitConverter.ToChar(raw, 0)}'");
                    break;

                case CorElementType.I1:
                    console.WriteLine($"  = {(sbyte)raw[0]}");
                    break;

                case CorElementType.U1:
                    console.WriteLine($"  = {raw[0]}");
                    break;

                case CorElementType.I2:
                    console.WriteLine($"  = {BitConverter.ToInt16(raw, 0)}");
                    break;

                case CorElementType.U2:
                    console.WriteLine($"  = {BitConverter.ToUInt16(raw, 0)}");
                    break;

                case CorElementType.I:
                case CorElementType.I4:
                    console.WriteLine($"  = {BitConverter.ToInt32(raw, 0)}");
                    break;

                case CorElementType.U:
                case CorElementType.U4:
                    console.WriteLine($"  = {BitConverter.ToUInt32(raw, 0)}");
                    break;

                case CorElementType.I8:
                    console.WriteLine($"  = {BitConverter.ToInt64(raw, 0)}");
                    break;

                case CorElementType.U8:
                    console.WriteLine($"  = {BitConverter.ToUInt64(raw, 0)}");
                    break;

                case CorElementType.R4:
                    console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  = {(double)BitConverter.ToSingle(raw, 0):F6}"));
                    break;

                case CorElementType.R8:
                    console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  = {BitConverter.ToDouble(raw, 0):F6}"));
                    break;

                case CorElementType.Object:
                    console.WriteLine("  = object");
                    break;

                default:
                    console.WriteLine($"  (Unhandled CorElementType: 0x{(int)elemType:x})");
                    break;
            }

            return 0;
        }

        private int PrintStringValue(ICorDebugValue value)
        {
            if (value is not ICorDebugStringValue stringValue)
            {
                return HResult.E_NOINTERFACE;
            }

            int hr = stringValue.GetString(out string text);
            if (hr < 0)
            {
                return hr;
            }

            console.WriteLine($" = \"{text}\"");
            return 0;
        }

        private int PrintSzArrayValue(
            ICorDebugValue value,
            ICorDebugILFrame ilFrame,
            int indent,
            string currentExpansion,
            int currentFrame)
        {
            if (value is not ICorDebugArrayValue arrayValue)
            {
                return HResult.E_NOINTERFACE;
            }

            int hr = arrayValue.GetRank(out uint rank);
            if (hr < 0)
            {
                return hr;
            }
            if (rank != 1)
            {
                return unchecked((int)0x8000FFFF);
            }

            hr = arrayValue.GetCount(out uint count);
            if (hr < 0)
            {
                return hr;
            }

            if (count == 0)
            {
                console.WriteLine("   (empty)");
            }
            else if (count == 1)
            {
                console.WriteLine("   (1 element)");
            }
            else
            {
                console.WriteLine($"   ({count} elements)");
            }

            if (!ShouldExpandVariable(varToExpand, currentExpansion))
            {
                return 0;
            }

            for (uint i = 0; i < count; i++)
            {
                WriteIndent(indent + 1);
                string elementExpansion = $"{currentExpansion}.[{i}]";

                bool printedType = false;
                if (arrayValue is ICorDebugValue2 value2 &&
                    value2.GetExactType(out ICorDebugType type) >= 0 && type is not null &&
                    type.GetFirstTypeParameter(out ICorDebugType elementType) >= 0 && elementType is not null &&
                    elementType.GetType(out CorElementType elemCode) >= 0 &&
                    elemCode is CorElementType.ValueType or CorElementType.Class or CorElementType.SzArray)
                {
                    console.Write(" |- ");
                    WriteManagedVar(elementExpansion, currentFrame, $"[{i}]");
                    console.Write($" = {GetTypeOfValue(elementType)}");
                    printedType = true;
                }

                if (!printedType)
                {
                    console.Write(" |- ");
                    WriteManagedVar(elementExpansion, currentFrame, $"[{i}]");
                }

                if ((hr = arrayValue.GetElementAtPosition(i, out ICorDebugValue elementValue)) < 0)
                {
                    return hr;
                }
                if ((hr = PrintValue(elementValue, ilFrame, indent + 1, elementExpansion, currentFrame)) < 0)
                {
                    return hr;
                }
            }

            return 0;
        }

        private void ProcessFields(
            ICorDebugValue inputValue,
            ICorDebugType? typeCast,
            ICorDebugILFrame ilFrame,
            int indent,
            string currentExpansion,
            int currentFrame)
        {
            if (!ShouldExpandVariable(varToExpand, currentExpansion))
            {
                return;
            }

            if (inputValue.DereferenceAndUnbox(out ICorDebugValue value, out bool isNull) < 0 || isNull)
            {
                return;
            }

            ICorDebugType? type = typeCast;
            if (type is null && (value is not ICorDebugValue2 value2 || value2.GetExactType(out type) < 0 || type is null))
            {
                return;
            }

            if (type.GetClass(out ICorDebugClass cls) < 0 || cls is null ||
                cls.GetModule(out ICorDebugModule module) < 0 || module is null ||
                cls.GetToken(out uint currentTypeDef) < 0)
            {
                return;
            }

            IMetaDataImport metadata = module.GetMetaDataImport();
            if (metadata is null)
            {
                return;
            }

            if (type.GetBase(out ICorDebugType baseType) >= 0 && baseType is not null)
            {
                string baseTypeName = GetTypeOfValue(baseType);
                if (baseTypeName.StartsWith("System.Enum", StringComparison.Ordinal))
                {
                    return;
                }
                if (!baseTypeName.StartsWith("System.Object", StringComparison.Ordinal) &&
                    !baseTypeName.StartsWith("System.ValueType", StringComparison.Ordinal))
                {
                    string baseExpansion = $"{currentExpansion}.[basetype]";
                    WriteIndent(indent);
                    console.Write($" |- {baseTypeName} ");
                    WriteManagedVar(baseExpansion, currentFrame, "[basetype]");
                    console.WriteLine();

                    if (ShouldExpandVariable(varToExpand, baseExpansion))
                    {
                        ProcessFields(inputValue, baseType, ilFrame, indent + 1, baseExpansion, currentFrame);
                    }
                }
            }

            foreach (uint fieldDef in metadata.EnumFields(currentTypeDef))
            {
                if (!metadata.TryGetFieldProps(fieldDef, out string fieldName, out FieldAttributes fieldAttributes) ||
                    (fieldAttributes & FieldAttributes.Literal) != 0)
                {
                    continue;
                }

                string fieldExpansion = $"{currentExpansion}.{fieldName}";
                WriteIndent(indent);

                ICorDebugValue? fieldVal = null;
                if ((fieldAttributes & FieldAttributes.Static) != 0)
                {
                    type.GetStaticFieldValue(fieldDef, ilFrame, out fieldVal);
                }
                else if (value is ICorDebugObjectValue objValue)
                {
                    objValue.GetFieldValue(cls, fieldDef, out fieldVal);
                }

                if (fieldVal is not null)
                {
                    string fieldTypeName = GetTypeOfValue(fieldVal);
                    console.Write($" |- {fieldTypeName} ");
                    WriteManagedVar(fieldExpansion, currentFrame, fieldName);
                    PrintValue(fieldVal, ilFrame, indent, fieldExpansion, currentFrame);
                }
                else
                {
                    console.WriteLine($" |- < unknown type > {fieldName}");
                }
            }
        }

        private int PrintEnumValue(ICorDebugValue inputValue, byte[] raw)
        {
            int hr = inputValue.DereferenceAndUnbox(out ICorDebugValue value, out _);
            if (hr < 0)
            {
                return hr;
            }
            if (value is not ICorDebugValue2 value2 ||
                value2.GetExactType(out ICorDebugType type) < 0 || type is null ||
                type.GetClass(out ICorDebugClass cls) < 0 || cls is null ||
                cls.GetModule(out ICorDebugModule module) < 0 || module is null ||
                cls.GetToken(out uint currentTypeDef) < 0)
            {
                return HResult.E_FAIL;
            }

            IMetaDataImport metadata = module.GetMetaDataImport();
            if (metadata is null)
            {
                return HResult.E_FAIL;
            }

            metadata.TryGetEnumUnderlyingType(currentTypeDef, out CorElementType underlyingType);

            bool isFirst = true;
            ulong remainingValue = BitConverter.ToUInt64(raw, 0);
            foreach (uint fieldDef in metadata.EnumFields(currentTypeDef))
            {
                if (!metadata.TryGetEnumFieldConstant(fieldDef, underlyingType, out string fieldName, out ulong constValue))
                {
                    continue;
                }

                if (constValue == remainingValue || (constValue != 0 && (constValue & remainingValue) == constValue))
                {
                    remainingValue &= ~constValue;
                    if (isFirst)
                    {
                        console.Write($" = {fieldName}");
                        isFirst = false;
                    }
                    else
                    {
                        console.Write($" | {fieldName}");
                    }
                }
            }

            return 0;
        }

        private string GetTypeOfValue(ICorDebugValue value)
        {
            if (value.GetType(out _) >= 0 &&
                value is ICorDebugValue2 value2 &&
                value2.GetExactType(out ICorDebugType type) >= 0 &&
                type is not null)
            {
                return GetTypeOfValue(type);
            }
            return "<unknown>";
        }

        private string GetTypeOfValue(ICorDebugType type)
        {
            if (type.GetType(out CorElementType elemType) < 0)
            {
                return "<unknown>";
            }

            switch (elemType)
            {
                case CorElementType.ValueType:
                case CorElementType.Class:
                    string name = elemType == CorElementType.ValueType ? "struct" : "class";
                    if (type.GetClass(out ICorDebugClass cls) >= 0 && cls is not null &&
                        cls.GetToken(out uint typeDef) >= 0 &&
                        cls.GetModule(out ICorDebugModule module) >= 0 && module is not null)
                    {
                        IMetaDataImport metadata = module.GetMetaDataImport();
                        if (metadata is not null)
                        {
                            string resolved = metadata.GetTypeDefName(typeDef);
                            if (!string.IsNullOrEmpty(resolved))
                            {
                                name = resolved;
                            }
                        }
                    }
                    return AppendGenericArgs(type, name);

                case CorElementType.Void: return "void";
                case CorElementType.Boolean: return "bool";
                case CorElementType.Char: return "char";
                case CorElementType.I1: return "signed byte";
                case CorElementType.U1: return "byte";
                case CorElementType.I2: return "short";
                case CorElementType.U2: return "unsigned short";
                case CorElementType.I4: return "int";
                case CorElementType.U4: return "unsigned int";
                case CorElementType.I8: return "long";
                case CorElementType.U8: return "unsigned long";
                case CorElementType.R4: return "float";
                case CorElementType.R8: return "double";
                case CorElementType.Object: return "object";
                case CorElementType.String: return "string";
                case CorElementType.I: return "IntPtr";
                case CorElementType.U: return "UIntPtr";
                case CorElementType.FnPtr: return "*(...)";
                case CorElementType.TypedByRef: return "typedbyref";

                case CorElementType.SzArray:
                case CorElementType.Array:
                case CorElementType.Byref:
                case CorElementType.Ptr:
                    string inner = type.GetFirstTypeParameter(out ICorDebugType firstParam) >= 0 && firstParam is not null
                        ? GetTypeOfValue(firstParam)
                        : "<unknown>";
                    if (elemType == CorElementType.SzArray)
                    {
                        return inner + "[]";
                    }
                    if (elemType == CorElementType.Array)
                    {
                        type.GetRank(out uint rank);
                        return rank > 1 ? $"{inner}[{new string(',', (int)rank - 1)}]" : $"{inner}[]";
                    }
                    return elemType == CorElementType.Byref ? inner + "&" : inner + "*";

                default:
                    return $"(Unhandled CorElementType: 0x{(int)elemType:x})";
            }
        }

        private string AppendGenericArgs(ICorDebugType type, string baseName)
        {
            if (type.EnumerateTypeParameters(out ICorDebugTypeEnum typeEnum) < 0 || typeEnum is null)
            {
                return baseName;
            }

            StringBuilder? sb = null;
            while (typeEnum.Next(out ICorDebugType typeParam) >= 0 && typeParam is not null)
            {
                if (sb is null)
                {
                    sb = new StringBuilder(baseName);
                    sb.Append('<');
                }
                else
                {
                    sb.Append(',');
                }
                sb.Append(GetTypeOfValue(typeParam));
            }

            if (sb is null)
            {
                return baseName;
            }
            sb.Append('>');
            return sb.ToString();
        }

        private bool IsEnum(ICorDebugValue inputValue)
        {
            if (inputValue.DereferenceAndUnbox(out ICorDebugValue value, out _) < 0)
            {
                return false;
            }
            if (value is not ICorDebugValue2 value2 ||
                value2.GetExactType(out ICorDebugType type) < 0 || type is null ||
                type.GetBase(out ICorDebugType baseType) < 0 || baseType is null)
            {
                return false;
            }
            return GetTypeOfValue(baseType).StartsWith("System.Enum", StringComparison.Ordinal);
        }

        private static bool ShouldExpandVariable(string? varToExpand, string currentExpansion)
        {
            if (string.IsNullOrEmpty(varToExpand) || string.IsNullOrEmpty(currentExpansion))
            {
                return false;
            }
            if (currentExpansion.Length > varToExpand.Length)
            {
                return false;
            }
            if (currentExpansion.Length < varToExpand.Length && varToExpand[currentExpansion.Length] != '.')
            {
                return false;
            }
            return varToExpand.StartsWith(currentExpansion, StringComparison.Ordinal);
        }

        private string GetMethodName(uint methodDef, IMetaDataImport metadata)
        {
            if (!metadata.TryGetMethodProps(methodDef, out uint typeDef, out string methodName, out _, out byte[] sigBytes))
            {
                return $"0x{methodDef:x8}";
            }

            string fullName = typeDef != 0 && metadata.GetTypeDefName(typeDef) is string typeName && typeName.Length > 0
                ? $"{typeName}.{methodName}"
                : methodName;

            if (sigBytes is null)
            {
                return fullName;
            }

            try
            {
                SosSignatureDecoder decoder = new(new ByteArrayMemoryService(sigBytes, memory.PointerSize), 0, metadata.ResolveTypeToken, resolveMethodTable: null, console.CancellationToken);
                return decoder.ReadSignature(fullName);
            }
            catch (DiagnosticsException)
            {
                return fullName;
            }
        }

        private ISymbolFile? OpenModuleSymbols(ICorDebugModule module, IMetaDataImport metadata)
        {
            if (module.IsDynamic(out int isDynamic) < 0 || isDynamic != 0)
            {
                return null;
            }

            if (module.GetBaseAddress(out ulong baseAddress) < 0 || baseAddress == 0 || module.GetSize(out uint size) < 0)
            {
                return null;
            }

            if (_symbolCache.TryGetValue(baseAddress, out ISymbolFile? cached))
            {
                return cached;
            }

            string moduleName = module.GetName();
            ISymbolFile? symbolFile = null;
            if (!string.IsNullOrEmpty(moduleName))
            {
                bool isFileLayout = target.OperatingSystem != OSPlatform.Windows;
                symbolFile = TryOpenModuleSymbols(moduleName, baseAddress, size, metadata, isFileLayout) ??
                    TryOpenModuleSymbols(moduleName, baseAddress, size, metadata, !isFileLayout);
            }

            _symbolCache[baseAddress] = symbolFile;
            return symbolFile;
        }

        private ISymbolFile? TryOpenModuleSymbols(string moduleName, ulong baseAddress, uint size, IMetaDataImport metadata, bool isFileLayout)
        {
            using Stream peStream = memory.CreateMemoryStream(baseAddress, size);
            return symbols.OpenSymbolFile(moduleName, isFileLayout, peStream) ??
                ClassicPdbReader.TryOpen(services, symbols, memory, metadata, moduleName, baseAddress, size, isFileLayout);
        }

        private void WritePointerAndIp(ulong sp, ulong ip)
        {
            console.Write($"{FormatAddress(sp)} ");
            string ipText = FormatDacAddress(ip, memory.PointerSize, upperCase: false);
            console.WriteDmlExec(ipText, dml && ip != 0 ? $"!U /d {ipText}" : null, forceDml: dml);
            console.Write(" ");
        }

        private void WriteManagedVar(string expansionName, int frame, string displayName) =>
            console.WriteDmlExec(displayName, dml ? $"!ClrStack -i {expansionName} {frame}" : null, forceDml: dml);

        private string FormatAddress(ulong address) =>
            FormatDacAddress(address, memory.PointerSize, upperCase: target.OperatingSystem == OSPlatform.Windows);

        private void WriteIndent(int indent)
        {
            for (int i = 0; i < indent; i++)
            {
                console.Write("    ");
            }
        }

        private sealed class ByteArrayMemoryService(byte[] bytes, int pointerSize) : IMemoryService
        {
            public int PointerSize => pointerSize;

            public bool ReadMemory(ulong address, Span<byte> buffer, out int bytesRead)
            {
                if (address >= (ulong)bytes.Length)
                {
                    bytesRead = 0;
                    return false;
                }

                int offset = (int)address;
                bytesRead = Math.Min(buffer.Length, bytes.Length - offset);
                bytes.AsSpan(offset, bytesRead).CopyTo(buffer);
                return bytesRead > 0;
            }

            public bool WriteMemory(ulong address, Span<byte> buffer, out int bytesWritten)
            {
                bytesWritten = 0;
                return false;
            }
        }
    }
}
