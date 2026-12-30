// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Graphs;
using Microsoft.Diagnostics.Tools.GCDump.CommandLine;
using Xunit;

namespace DotnetGCDump.UnitTests;

public class PrintReportHelperTests
{
    [Fact]
    public void ReportListsTotalBytesPerTypeInDescendingOrder()
    {
        MemoryGraph memoryGraph = new(10);
        AddNodes(memoryGraph, "SingleLargeObject", 5_000);
        AddNodes(memoryGraph, "ManySmallObjects", 1_000, 2_000, 3_000);
        memoryGraph.RootIndex = memoryGraph.CreateNode();
        memoryGraph.SetNode(memoryGraph.RootIndex, memoryGraph.CreateType("[root]"), 0, new GrowableArray<NodeIndex>());
        memoryGraph.AllowReading();

        string[] lines = GetReport(memoryGraph).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal($"{11_000,15:N0}  GC Heap bytes", lines[0]);
        Assert.Equal($"{6_000,15:N0}  {3,8:N0}  ManySmallObjects", lines[^2]);
        Assert.Equal($"{5_000,15:N0}  {1,8:N0}  SingleLargeObject", lines[^1]);
    }

    private static void AddNodes(MemoryGraph memoryGraph, string typeName, params int[] sizes)
    {
        NodeTypeIndex typeIndex = memoryGraph.CreateType(typeName);
        foreach (int size in sizes)
        {
            memoryGraph.SetNode(memoryGraph.CreateNode(), typeIndex, size, new GrowableArray<NodeIndex>());
        }
    }

    private static string GetReport(MemoryGraph memoryGraph)
    {
        TextWriter originalOut = Console.Out;
        using StringWriter writer = new(CultureInfo.CurrentCulture);
        Console.SetOut(writer);
        try
        {
            memoryGraph.WriteToStdOut();
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        return writer.ToString();
    }
}
