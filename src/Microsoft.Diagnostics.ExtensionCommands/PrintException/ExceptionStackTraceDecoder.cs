// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using Microsoft.Diagnostics.DataContractReader.Legacy;
using Microsoft.Diagnostics.DebugServices;
using static Microsoft.Diagnostics.DebugServices.Interop.ClrData.ClrDataAddressHelpers;

namespace Microsoft.Diagnostics.ExtensionCommands
{
    internal readonly struct ExceptionStackTraceDecoder
    {
        internal enum Status
        {
            Ready,
            Missing,
            Unavailable,
            InvalidCount,
        }

        internal readonly record struct Frame(ulong InstructionPointer, ulong StackPointer, ClrDataAddress MethodDesc);

        private readonly IMemoryService _memory;
        private readonly ulong _firstFrame;

        internal ulong Count { get; }

        private ExceptionStackTraceDecoder(IMemoryService memory, ulong firstFrame, ulong count)
        {
            _memory = memory;
            _firstFrame = firstFrame;
            Count = count;
        }

        internal static unsafe Status Open(ISOSDacInterface dac, IMemoryService memory, IRuntime runtime, ClrDataAddress address,
            ClrDataAddress objectTable, out ExceptionStackTraceDecoder trace)
        {
            trace = default;
            int pointerSize = memory.PointerSize;
            DacpObjectData array = default;
            if (address != 0 && dac.GetObjectData(address, &array) == 0 && array.ElementTypeHandle == objectTable)
            {
                address = memory.ReadPointer(ToTargetAddress(array.ArrayDataPtr, pointerSize), out ulong inner)
                    ? ToClrDataAddress(inner, pointerSize) : 0;
            }
            if (address == 0)
            {
                return Status.Missing;
            }

            // .NET 9 split the pointer-sized count slot into two 32-bit fields.
            bool modern = runtime.RuntimeType != RuntimeType.Desktop && runtime.RuntimeVersion.Major >= 9;
            uint headerSize = (uint)((modern ? 8 : pointerSize) + pointerSize);
            if (dac.GetObjectData(address, &array) != 0 || array.ObjectType != DacpObjectType.OBJ_ARRAY ||
                array.dwComponentSize != 1 || array.dwNumComponents < headerSize)
            {
                return Status.Unavailable;
            }
            ulong data = ToTargetAddress(array.ArrayDataPtr, pointerSize);
            if (!TryReadCount(memory, data, modern, out ulong count))
            {
                return Status.Unavailable;
            }
            if (count == 0 || count > (array.dwNumComponents - headerSize) / (uint)(4 * pointerSize))
            {
                return Status.InvalidCount;
            }

            trace = new ExceptionStackTraceDecoder(memory, data + headerSize, count);
            return Status.Ready;
        }

        internal bool TryReadFrame(ulong index, out Frame frame)
        {
            frame = default;
            if (index >= Count)
            {
                return false;
            }
            uint pointerSize = (uint)_memory.PointerSize;
            ulong address = _firstFrame + index * 4 * pointerSize;
            if (!_memory.ReadPointer(address, out ulong ip) ||
                !_memory.ReadPointer(address + pointerSize, out ulong sp) ||
                !_memory.ReadPointer(address + 2 * pointerSize, out ulong method))
            {
                return false;
            }

            frame = new Frame(ip, sp, ToClrDataAddress(method, (int)pointerSize));
            return true;
        }

        private static bool TryReadCount(IMemoryService memory, ulong address, bool modern, out ulong count)
        {
            if (modern)
            {
                bool read = memory.ReadDword(address, out uint word);
                count = word;
                return read;
            }
            return memory.ReadPointer(address, out count);
        }
    }
}
