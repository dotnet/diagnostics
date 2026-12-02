// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Threading;

namespace DesktopTestApp
{
    public class TestClass
    {
        public static int Park(string readyEventName)
        {
            ParkLevel1(readyEventName);
            return 0;
        }

        private static void ParkLevel1(string readyEventName)
        {
            ParkLevel2(readyEventName);
        }

        private static void ParkLevel2(string readyEventName)
        {
            using (EventWaitHandle ready = EventWaitHandle.OpenExisting(readyEventName))
            {
                ready.Set();
            }

            Thread.Sleep(Timeout.Infinite);
        }
    }
}
