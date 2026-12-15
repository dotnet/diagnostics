// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Diagnostics.DebugServices.Implementation;
using Microsoft.Diagnostics.DebugServices.Interop.DbgEng;
using Xunit;

namespace Microsoft.Diagnostics.DebugServices.UnitTests
{
    public unsafe class DebuggerServicesTests
    {
        private const ulong SymbolAddress = 0x7ff000010000;
        private const string PublicName = "StablePublicName_\u03bb";

        [Theory]
        [InlineData(0UL, 1)]
        [InlineData(0x35UL, 2)]
        public void PublicSymbolLookupUsesOrdinaryDisplacement(ulong offset, int nullTerminators)
        {
            using TestComProxy<INativeDebugAdvanced2> advanced = CreateAdvanced(_ => PublicName, nullTerminators);
            using TestComProxy<INativeDebugSymbols3> symbols = CreateSymbols(SymbolAddress + offset, offset);
            DbgEngModuleSymbols moduleSymbols = new(advanced.Proxy, symbols.Proxy);

            HResult hr = moduleSymbols.GetSymbolByOffset(SymbolAddress + offset, out string name, out ulong displacement);

            Assert.Equal(HResult.S_OK, (int)hr);
            Assert.Equal(PublicName, name);
            Assert.Equal(offset, displacement);
        }

        [Fact]
        public void ExportLookupRetriesAtSymbolBase()
        {
            List<ulong> addresses = new();
            using TestComProxy<INativeDebugAdvanced2> advanced = CreateAdvanced(address => {
                addresses.Add(address);
                return address == SymbolAddress ? PublicName : string.Empty;
            });
            int ordinaryLookups = 0;
            using TestComProxy<INativeDebugSymbols3> symbols = CreateSymbols(
                SymbolAddress + 0x35,
                0x35,
                onLookup: () => ordinaryLookups++);
            DbgEngModuleSymbols moduleSymbols = new(advanced.Proxy, symbols.Proxy);

            HResult hr = moduleSymbols.GetSymbolByOffset(SymbolAddress + 0x35, out string name, out ulong displacement);

            Assert.Equal(HResult.S_OK, (int)hr);
            Assert.Equal(PublicName, name);
            Assert.Equal(0x35UL, displacement);
            Assert.Contains(SymbolAddress + 0x35, addresses);
            Assert.Contains(SymbolAddress, addresses);
            Assert.Equal(1, ordinaryLookups);
        }

        [Theory]
        [InlineData(HResult.S_FALSE)]
        [InlineData(HResult.E_FAIL)]
        public void OrdinaryLookupFailureDoesNotReturnAPartialResult(int result)
        {
            using TestComProxy<INativeDebugAdvanced2> advanced = CreateAdvanced(_ => PublicName);
            using TestComProxy<INativeDebugSymbols3> symbols = CreateSymbols(SymbolAddress + 1, 1, lookupResult: result);
            DbgEngModuleSymbols moduleSymbols = new(advanced.Proxy, symbols.Proxy);

            HResult hr = moduleSymbols.GetSymbolByOffset(SymbolAddress + 1, out string name, out ulong displacement);

            Assert.Equal(result, (int)hr);
            Assert.Null(name);
            Assert.Equal(0UL, displacement);
        }

        [Fact]
        public void PublicNameLookupFailureDoesNotPerformOrdinaryLookup()
        {
            using TestComProxy<INativeDebugAdvanced2> advanced = CreateAdvanced((_, _, _) => HResult.E_FAIL);
            using TestComProxy<INativeDebugSymbols3> symbols = CreateSymbols(SymbolAddress, 0,
                onLookup: () => throw new InvalidOperationException("Unexpected ordinary lookup."));
            DbgEngModuleSymbols moduleSymbols = new(advanced.Proxy, symbols.Proxy);

            HResult hr = moduleSymbols.GetSymbolByOffset(SymbolAddress, out string name, out ulong displacement);

            Assert.Equal(HResult.E_FAIL, (int)hr);
            Assert.Null(name);
            Assert.Equal(0UL, displacement);
        }

        [Fact]
        public void InvalidOrdinaryDisplacementDoesNotUnderflowSymbolBase()
        {
            using TestComProxy<INativeDebugAdvanced2> advanced = CreateAdvanced(_ => string.Empty);
            using TestComProxy<INativeDebugSymbols3> symbols = CreateSymbols(SymbolAddress, SymbolAddress + 1);
            DbgEngModuleSymbols moduleSymbols = new(advanced.Proxy, symbols.Proxy);

            HResult hr = moduleSymbols.GetSymbolByOffset(SymbolAddress, out string name, out ulong displacement);

            Assert.Equal(HResult.E_FAIL, (int)hr);
            Assert.Null(name);
            Assert.Equal(0UL, displacement);
        }

        [Fact]
        public void EmptyPublicNameAfterExportRetryDoesNotReturnAPartialResult()
        {
            using TestComProxy<INativeDebugAdvanced2> advanced = CreateAdvanced(_ => string.Empty);
            using TestComProxy<INativeDebugSymbols3> symbols = CreateSymbols(SymbolAddress + 0x35, 0x35);
            DbgEngModuleSymbols moduleSymbols = new(advanced.Proxy, symbols.Proxy);

            HResult hr = moduleSymbols.GetSymbolByOffset(SymbolAddress + 0x35, out string name, out ulong displacement);

            Assert.Equal(HResult.E_FAIL, (int)hr);
            Assert.Null(name);
            Assert.Equal(0UL, displacement);
        }

        [Fact]
        public void NativeDebugAdvanced2UsesNativeVTableAndBalancesReferences()
        {
            TestDebugAdvanced advanced = new();
            int finalReferenceCount = -1;
            try
            {
                Assert.Equal(1, advanced.ReferenceCount);
                INativeDebugAdvanced2 proxy = UniqueComInterfaceMarshaller<INativeDebugAdvanced2>.ConvertToManaged((void*)advanced.Interface);
                try
                {
                    int infoSize = 0;
                    HResult hr = proxy.GetSymbolInformation(
                        DEBUG_SYMINFO.GET_SYMBOL_NAME_BY_OFFSET_AND_TAG_WIDE,
                        SymbolAddress,
                        10,
                        null,
                        0,
                        &infoSize,
                        null,
                        0,
                        null);
                    Assert.Equal(HResult.S_FALSE, (int)hr);
                    Assert.Equal(advanced.SymbolBytes.Length, infoSize);

                    byte[] buffer = new byte[infoSize];
                    fixed (byte* bufferPtr = buffer)
                    {
                        hr = proxy.GetSymbolInformation(
                            DEBUG_SYMINFO.GET_SYMBOL_NAME_BY_OFFSET_AND_TAG_WIDE,
                            SymbolAddress,
                            10,
                            bufferPtr,
                            buffer.Length,
                            &infoSize,
                            null,
                            0,
                            null);
                    }
                    Assert.Equal(HResult.S_OK, (int)hr);
                    Assert.Equal(advanced.SymbolBytes.Length, infoSize);
                    Assert.Equal(advanced.SymbolBytes, buffer);
                    Assert.Equal(new[] { 0, buffer.Length }, advanced.BufferSizes);
                    Assert.Equal(DEBUG_SYMINFO.GET_SYMBOL_NAME_BY_OFFSET_AND_TAG_WIDE, advanced.Which);
                    Assert.Equal(SymbolAddress, advanced.Arg64);
                    Assert.Equal(10U, advanced.Arg32);
                    Assert.True(advanced.StringBufferWasNull);
                }
                finally
                {
                    ComWrapper.FinalReleaseUniqueProxy((ComObject)(object)proxy);
                }
                Assert.Equal(1, advanced.ReferenceCount);
            }
            finally
            {
                finalReferenceCount = advanced.Release();
            }
            Assert.Equal(0, finalReferenceCount);
            Assert.True(advanced.Destroyed);
        }

        [Fact]
        public void NativeDebugSymbols3Preserves64BitDisplacementAndBalancesReferences()
        {
            TestDebugSymbols symbols = new();
            int finalReferenceCount = -1;
            try
            {
                Assert.Equal(1, symbols.ReferenceCount);
                INativeDebugSymbols3 proxy = UniqueComInterfaceMarshaller<INativeDebugSymbols3>.ConvertToManaged((void*)symbols.Interface);
                try
                {
                    ulong displacement = 0;
                    HResult hr = proxy.GetNameByOffsetWide(SymbolAddress, null, 0, null, &displacement);

                    Assert.Equal(HResult.S_OK, (int)hr);
                    Assert.Equal(TestDebugSymbols.Displacement, displacement);
                    Assert.Equal(SymbolAddress, symbols.Offset);
                    Assert.True(symbols.NameBufferWasNull);
                    Assert.Equal(0U, symbols.NameBufferSize);
                    Assert.True(symbols.NameSizeWasNull);
                }
                finally
                {
                    ComWrapper.FinalReleaseUniqueProxy((ComObject)(object)proxy);
                }
                Assert.Equal(1, symbols.ReferenceCount);
            }
            finally
            {
                finalReferenceCount = symbols.Release();
            }
            Assert.Equal(0, finalReferenceCount);
            Assert.True(symbols.Destroyed);
        }

        private static TestComProxy<INativeDebugAdvanced2> CreateAdvanced(Func<ulong, string> getName, int nullTerminators = 2)
        {
            return CreateAdvanced((ulong address, IntPtr buffer, IntPtr infoSize) => {
                byte[] name = Encoding.Unicode.GetBytes(getName(address) + new string('\0', nullTerminators));
                Marshal.WriteInt32(infoSize, name.Length);
                if (buffer != IntPtr.Zero)
                {
                    Marshal.Copy(name, 0, buffer, name.Length);
                    return HResult.S_OK;
                }
                return HResult.S_FALSE;
            });
        }

        private static TestComProxy<INativeDebugAdvanced2> CreateAdvanced(Func<ulong, IntPtr, IntPtr, int> handler)
        {
            TestDebugAdvanced advanced = new(handler);
            return new TestComProxy<INativeDebugAdvanced2>(
                advanced,
                UniqueComInterfaceMarshaller<INativeDebugAdvanced2>.ConvertToManaged((void*)advanced.Interface));
        }

        private static TestComProxy<INativeDebugSymbols3> CreateSymbols(
            ulong expectedAddress,
            ulong displacement,
            int lookupResult = 0,
            Action onLookup = null)
        {
            TestDebugSymbols symbols = new((ulong offset, IntPtr displacementPtr) => {
                Assert.Equal(expectedAddress, offset);
                onLookup?.Invoke();
                Marshal.WriteInt64(displacementPtr, unchecked((long)displacement));
                return lookupResult;
            });
            return new TestComProxy<INativeDebugSymbols3>(
                symbols,
                UniqueComInterfaceMarshaller<INativeDebugSymbols3>.ConvertToManaged((void*)symbols.Interface));
        }

        private sealed class TestComProxy<T> : IDisposable where T : class
        {
            private readonly TestCOMObject _owner;

            public TestComProxy(TestCOMObject owner, T proxy)
            {
                _owner = owner;
                Proxy = proxy;
            }

            public T Proxy { get; }

            public void Dispose()
            {
                if ((object)Proxy is ComObject comObject)
                {
                    ComWrapper.FinalReleaseUniqueProxy(comObject);
                }
                _owner.Release();
            }
        }

        private abstract class TestCOMObject : COMCallableIUnknown
        {
            public int ReferenceCount
            {
                get
                {
                    int count = AddRef();
                    Release();
                    return count - 1;
                }
            }

            public bool Destroyed { get; private set; }

            protected override void Destroy() => Destroyed = true;

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            protected delegate int UnusedDelegate(IntPtr self);

            protected static int Unused(IntPtr self) => HResult.E_NOTIMPL;
        }

        private sealed class TestDebugAdvanced : TestCOMObject
        {
            private readonly Func<ulong, IntPtr, IntPtr, int> _handler;

            public TestDebugAdvanced(Func<ulong, IntPtr, IntPtr, int> handler = null)
            {
                _handler = handler;
                VTableBuilder builder = AddInterface(typeof(INativeDebugAdvanced2).GUID, validate: false);
                for (int i = 0; i < 5; i++)
                {
                    builder.AddMethod(new UnusedDelegate(Unused));
                }
                builder.AddMethod(new GetSymbolInformationDelegate(GetSymbolInformation));
                Interface = builder.Complete();
                AddRef();
            }

            public IntPtr Interface { get; }
            public byte[] SymbolBytes { get; } = Encoding.Unicode.GetBytes(PublicName + '\0');
            public List<int> BufferSizes { get; } = new();
            public DEBUG_SYMINFO Which { get; private set; }
            public ulong Arg64 { get; private set; }
            public uint Arg32 { get; private set; }
            public bool StringBufferWasNull { get; private set; }

            private int GetSymbolInformation(
                IntPtr self,
                DEBUG_SYMINFO which,
                ulong arg64,
                uint arg32,
                IntPtr buffer,
                int bufferSize,
                IntPtr infoSize,
                IntPtr stringBuffer,
                int stringBufferSize,
                IntPtr stringSize)
            {
                Which = which;
                Arg64 = arg64;
                Arg32 = arg32;
                BufferSizes.Add(bufferSize);
                StringBufferWasNull = stringBuffer == IntPtr.Zero && stringBufferSize == 0 && stringSize == IntPtr.Zero;
                if (_handler is not null)
                {
                    Assert.Equal(DEBUG_SYMINFO.GET_SYMBOL_NAME_BY_OFFSET_AND_TAG_WIDE, which);
                    Assert.Equal(10U, arg32);
                    return _handler(arg64, buffer, infoSize);
                }
                Marshal.WriteInt32(infoSize, SymbolBytes.Length);
                if (buffer == IntPtr.Zero)
                {
                    return HResult.S_FALSE;
                }
                Marshal.Copy(SymbolBytes, 0, buffer, SymbolBytes.Length);
                return HResult.S_OK;
            }

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate int GetSymbolInformationDelegate(
                IntPtr self,
                DEBUG_SYMINFO which,
                ulong arg64,
                uint arg32,
                IntPtr buffer,
                int bufferSize,
                IntPtr infoSize,
                IntPtr stringBuffer,
                int stringBufferSize,
                IntPtr stringSize);
        }

        private sealed class TestDebugSymbols : TestCOMObject
        {
            public const ulong Displacement = 0x1_0000_0035;
            private readonly Func<ulong, IntPtr, int> _handler;

            public TestDebugSymbols(Func<ulong, IntPtr, int> handler = null)
            {
                _handler = handler;
                VTableBuilder builder = AddInterface(typeof(INativeDebugSymbols3).GUID, validate: false);
                for (int i = 0; i < 57; i++)
                {
                    builder.AddMethod(new UnusedDelegate(Unused));
                }
                builder.AddMethod(new GetNameByOffsetWideDelegate(GetNameByOffsetWide));
                Interface = builder.Complete();
                AddRef();
            }

            public IntPtr Interface { get; }
            public ulong Offset { get; private set; }
            public bool NameBufferWasNull { get; private set; }
            public uint NameBufferSize { get; private set; }
            public bool NameSizeWasNull { get; private set; }

            private int GetNameByOffsetWide(
                IntPtr self,
                ulong offset,
                IntPtr nameBuffer,
                uint nameBufferSize,
                IntPtr nameSize,
                IntPtr displacement)
            {
                Offset = offset;
                NameBufferWasNull = nameBuffer == IntPtr.Zero;
                NameBufferSize = nameBufferSize;
                NameSizeWasNull = nameSize == IntPtr.Zero;
                if (_handler is not null)
                {
                    Assert.True(NameBufferWasNull);
                    Assert.Equal(0U, NameBufferSize);
                    Assert.True(NameSizeWasNull);
                    return _handler(offset, displacement);
                }
                Marshal.WriteInt64(displacement, unchecked((long)Displacement));
                return HResult.S_OK;
            }

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            private delegate int GetNameByOffsetWideDelegate(
                IntPtr self,
                ulong offset,
                IntPtr nameBuffer,
                uint nameBufferSize,
                IntPtr nameSize,
                IntPtr displacement);
        }
    }
}

