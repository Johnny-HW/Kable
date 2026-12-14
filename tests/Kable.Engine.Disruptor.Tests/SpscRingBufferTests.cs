namespace Kable.Tests.Cases.Engine;

using System;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine.Disruptor;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SpscRingBufferTests
{
    private sealed class TestItem
    {
        public int Id { get; }
        public TestItem(int id) => Id = id;
    }

    [Fact]
    public void SpscRingBuffer_SequentialEnqueueDequeue_MaintainsFIFOOrder()
    {
        var ring = new SpscRingBuffer<TestItem>(16);

        for (int i = 0; i < 10; i++)
        {
            ring.TryEnqueue(new TestItem(i)).ShouldBeTrue();
        }

        ring.Count.ShouldBe(10);

        for (int i = 0; i < 10; i++)
        {
            ring.TryDequeue(out var item).ShouldBeTrue();
            item.ShouldNotBeNull();
            item.Id.ShouldBe(i);
        }

        ring.Count.ShouldBe(0);
        ring.TryDequeue(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task SpscRingBuffer_ConcurrentProducerConsumer_NeverLosesData()
    {
        const int count = 50_000;
        var ring = new SpscRingBuffer<TestItem>(1024);

        var producer = Task.Run(() =>
        {
            for (int i = 0; i < count; i++)
            {
                while (!ring.TryEnqueue(new TestItem(i)))
                {
                    Thread.Yield();
                }
            }
        });

        int receivedCount = 0;
        var consumer = Task.Run(() =>
        {
            int expected = 0;
            while (expected < count)
            {
                if (ring.TryDequeue(out var item) && item != null)
                {
                    item.Id.ShouldBe(expected);
                    expected++;
                    receivedCount++;
                }
                else
                {
                    Thread.Yield();
                }
            }
        });

        await Task.WhenAll(producer, consumer);
        receivedCount.ShouldBe(count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    [InlineData(int.MinValue)]
    [InlineData(3)]
    public void SpscRingBuffer_InvalidCapacity_ThrowsArgumentException(int invalidCapacity)
    {
        Should.Throw<ArgumentException>(() => _ = new SpscRingBuffer<TestItem>(invalidCapacity));
    }
}
