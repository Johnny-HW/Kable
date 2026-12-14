namespace Kable.Tests.Cases.Observability;

using Kable.Core.Metrics;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class LatencyConcurrencyTests
{
    [Fact]
    public void ConcurrentWritersKeepEverySampleBeforeCapacity()
    {
        const int count = 50000;
        var collector = new ZeroAllocLatencyCollector(count);
        Parallel.For(0, count, _ => collector.RecordTicks(100));
        collector.Count.ShouldBe(count);
        var summary = collector.ComputeSummary();
        summary.Count.ShouldBe(count);
        summary.CoefficientOfVariation.ShouldBe(0);
    }

    [Fact]
    public void SnapshotAndResetAreSafeDuringRecording()
    {
        var collector = new ZeroAllocLatencyCollector(8);
        Parallel.Invoke(
            () => { for (int i = 0; i < 10000; i++) collector.RecordTicks(100); },
            () => { for (int i = 0; i < 1000; i++) collector.ComputeSummary().Count.ShouldBeInRange(0, 8); },
            () => { for (int i = 0; i < 1000; i++) collector.Reset(); });
    }
}
