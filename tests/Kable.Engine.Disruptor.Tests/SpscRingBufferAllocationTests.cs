namespace Kable.Engine.Disruptor.Tests;

using Common.Testing.Traits;
using Kable.Engine.Disruptor;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SpscRingBufferAllocationTests
{
    private sealed class PooledPacket
    {
        public int Id { get; }
        public PooledPacket(int id) => Id = id;
    }

    [Fact]
    public void SpscRingBuffer_EnqueueDequeueLoop_ShouldAllocateZeroBytes()
    {
        var ring = new SpscRingBuffer<PooledPacket>(1024);
        var item = new PooledPacket(42);

        DisruptorAllocationAssert.AssertZeroAllocation(() =>
        {
            ring.TryEnqueue(item);
            ring.TryDequeue(out _);
        }, iterations: 100_000);
    }
}
