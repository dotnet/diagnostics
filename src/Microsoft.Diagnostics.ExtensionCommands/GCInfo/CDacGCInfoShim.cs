// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Microsoft.Diagnostics.DataContractReader
{
    public readonly record struct TargetPointer(ulong Value)
    {
        public static readonly TargetPointer Null = new(0);

        public static implicit operator ulong(TargetPointer pointer) => pointer.Value;
        public static implicit operator TargetPointer(ulong value) => new(value);

        public static TargetPointer operator +(TargetPointer left, ulong right) => new(left.Value + right);
        public static TargetPointer operator +(TargetPointer left, uint right) => new(left.Value + right);
        public static TargetPointer operator +(TargetPointer left, int right) => new(unchecked(left.Value + (ulong)right));
        public static ulong operator -(TargetPointer left, TargetPointer right) => left.Value - right.Value;
        public static TargetPointer operator ++(TargetPointer pointer) => new(pointer.Value + 1);
    }

    internal sealed class TruncatedGCInfoException : Exception
    {
        public TruncatedGCInfoException() : base("GC info buffer is truncated.") { }
    }

    public sealed class Target
    {
        private readonly byte[] _data;
        private readonly RuntimeInfoShim _runtimeInfo;

        public Target(byte[] data, Architecture architecture)
        {
            _data = data;
            PointerSize = architecture is Architecture.X86 or Architecture.Arm ? 4 : 8;
            IsLittleEndian = true;
            _runtimeInfo = new RuntimeInfoShim(architecture);
            Contracts = new ContractRegistryShim(_runtimeInfo);
        }

        public int PointerSize { get; }
        public bool IsLittleEndian { get; }
        public int Length => _data.Length;
        internal ContractRegistryShim Contracts { get; }

        public T Read<T>(TargetPointer address) where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
        {
            ulong offset = address.Value;
            int size = Unsafe.SizeOf<T>();
            if (offset > (ulong)_data.Length || (ulong)_data.Length - offset < (ulong)size)
            {
                throw new TruncatedGCInfoException();
            }
            return MemoryMarshal.Read<T>(_data.AsSpan((int)offset, size));
        }

        public TargetPointer ReadPointer(TargetPointer address) =>
            PointerSize == 4 ? new TargetPointer(Read<uint>(address)) : new TargetPointer(Read<ulong>(address));

        internal int ReadBytes(ulong offset, Span<byte> destination)
        {
            if (offset >= (ulong)_data.Length)
            {
                return 0;
            }
            int available = (int)Math.Min((ulong)destination.Length, (ulong)_data.Length - offset);
            _data.AsSpan((int)offset, available).CopyTo(destination);
            return available;
        }

        internal sealed class ContractRegistryShim(RuntimeInfoShim runtimeInfo)
        {
            public RuntimeInfoShim RuntimeInfo { get; } = runtimeInfo;
        }

        internal sealed class RuntimeInfoShim(Architecture architecture)
        {
            private readonly Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture _arch = architecture switch
            {
                Architecture.X86 => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.X86,
                Architecture.X64 => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.X64,
                Architecture.Arm => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.Arm,
                Architecture.Arm64 => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.Arm64,
                Architecture.LoongArch64 => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.LoongArch64,
                (Architecture)9 => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.RiscV64,
                _ => Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture.Unknown,
            };

            public Microsoft.Diagnostics.DataContractReader.Contracts.RuntimeInfoArchitecture GetTargetArchitecture() => _arch;
        }
    }

    internal sealed class TargetStream : Stream
    {
        private readonly Target _target;
        private readonly ulong _baseAddress;
        private readonly long _length;
        private long _position;

        public TargetStream(Target target, TargetPointer baseAddress, long length)
        {
            _target = target;
            _baseAddress = baseAddress.Value;
            // Use the full buffer read from target memory rather than cDAC's arbitrary 10 KB cap.
            _ = length;
            _length = target.Length > (long)_baseAddress ? target.Length - (long)_baseAddress : 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position < 0 || _position >= _length)
            {
                return 0;
            }
            int toRead = (int)Math.Min(buffer.Length, _length - _position);
            int read = _target.ReadBytes(_baseAddress + (ulong)_position, buffer[..toRead]);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

namespace Microsoft.Diagnostics.DataContractReader.Contracts
{
    public interface IContract
    {
        static virtual string Name => throw new NotImplementedException();
    }

    public enum RuntimeInfoArchitecture : uint
    {
        Unknown = 0,
        X86,
        X64,
        Arm,
        Arm64,
        Wasm,
        S390x,
        LoongArch64,
        Armv6,
        Ppc64le,
        RiscV64,
    }

    public enum GenericContextLoc
    {
        None,
        InstArgMethodDesc,
        InstArgMethodTable,
        ThisPtr,
    }
}

namespace ILCompiler.ObjectWriter
{
    internal static class DwarfHelper
    {
        public static ulong ReadULEB128(ReadOnlySpan<byte> buffer, out int bytesRead)
        {
            ulong result = 0;
            int shift = 0;
            bytesRead = 0;
            while (bytesRead < buffer.Length)
            {
                byte b = buffer[bytesRead++];
                result |= (ulong)(b & 0x7Fu) << shift;
                if ((b & 0x80) == 0)
                {
                    return result;
                }
                shift += 7;
            }
            throw new Microsoft.Diagnostics.DataContractReader.TruncatedGCInfoException();
        }
    }
}
