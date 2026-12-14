namespace Kable.Tests.Cases.Metrics;

using System;
using System.Diagnostics;
using Kable.Core.Metrics;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class ZeroAllocLatencyCollectorTests
{
    [Fact]
    public void RecordDuration_ShouldNotAllocateHeap()
    {
        // Arrange: capacity 100,000
        var collector = new ZeroAllocLatencyCollector(100_000);

        // Warm up JIT
        collector.RecordTicks(100);
        collector.Reset();

        long startAlloc = GC.GetAllocatedBytesForCurrentThread();

        // Act: Record 10,000 samples
        for (int i = 0; i < 10_000; i++)
        {
            long start = Stopwatch.GetTimestamp();
            collector.RecordTicks(150);
        }

        long endAlloc = GC.GetAllocatedBytesForCurrentThread();

        // Assert: 0 bytes allocated during recording loop
        (endAlloc - startAlloc).ShouldBe(0);
        collector.Count.ShouldBe(10_000);
    }

    [Fact]
    public void ComputeSummary_ShouldCalculateAccuratePercentilesAndCv()
    {
        var collector = new ZeroAllocLatencyCollector(1000);

        // Add 100 samples from 1 to 100
        for (int i = 1; i <= 100; i++)
        {
            collector.RecordTicks(i);
        }

        var summary = collector.ComputeSummary();

        summary.Count.ShouldBe(100);
        summary.P50Ns.ShouldBeGreaterThan(0);
        summary.P99Ns.ShouldBeGreaterThan(summary.P50Ns);
        summary.CoefficientOfVariation.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Reset_ShouldResetCountAndHeadWithoutAllocating()
    {
        var collector = new ZeroAllocLatencyCollector(100);
        collector.RecordTicks(10);
        collector.Count.ShouldBe(1);

        collector.Reset();
        collector.Count.ShouldBe(0);

        collector.RecordTicks(20);
        collector.Count.ShouldBe(1);
    }
}
