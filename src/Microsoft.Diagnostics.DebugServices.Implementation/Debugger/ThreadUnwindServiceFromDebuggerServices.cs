// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Diagnostics.DebugServices;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    internal sealed class ThreadUnwindServiceFromDebuggerServices : IThreadUnwindService
    {
        private readonly IDebuggerServices _debuggerServices;

        public ThreadUnwindServiceFromDebuggerServices(IDebuggerServices debuggerServices)
        {
            _debuggerServices = debuggerServices;
        }

        public int Unwind(uint threadId, Span<byte> context)
        {
            return _debuggerServices.VirtualUnwind(threadId, context);
        }
    }
}
