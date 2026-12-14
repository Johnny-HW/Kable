namespace Kable.SharedMemory.Tests.Memory;

using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.SharedMemory.Memory;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class RingBufferLifetimeTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(3)]
    public void Create_InvalidCapacity_IsRejectedBeforeMapping(int capacity)
        => Should.Throw<ArgumentException>(() => SharedMemoryRingBuffer.Create(
            "invalid_" + Guid.NewGuid().ToString("N"), capacity));

    [Fact]
    public async Task DisposedEndpoint_AllQueriesAndRepeatedClosure_AreSafe()
    {
        using var pair = new RingBufferPair();
        pair.Reader.Dispose();
        pair.Reader.Dispose();
        pair.Reader.Close();
        pair.Reader.IsClosed.ShouldBeTrue();
        pair.Reader.Read(new byte[1]).ShouldBe(0);
        pair.Reader.Write(new byte[1]).ShouldBe(0);
        pair.Reader.WaitForData(0).ShouldBeTrue();
        pair.Reader.WaitForSpace(0).ShouldBeTrue();
        (await pair.Reader.WaitForDataAsync()).ShouldBeTrue();
        (await pair.Reader.WaitForSpaceAsync()).ShouldBeTrue();
        pair.Writer.IsClosed.ShouldBeTrue();
    }

    [Fact]
    public async Task WaitAsync_OppositeDirections_OnSameEndpointAreIndependent()
    {
        using var pair = new RingBufferPair();
        Task<bool> data = pair.Writer.WaitForDataAsync().AsTask();
        (await pair.Writer.WaitForSpaceAsync()).ShouldBeTrue();
        pair.Reader.Close();
        (await data.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SynchronousWait_WhenCanceled_SupportsCancellationAndReuse(bool space)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        using var cancellation = new CancellationTokenSource();
        var started = new AsyncTestSignal();
        Task<bool> wait = Task.Run(() =>
        {
            started.Set();
            return space ? pair.Writer.WaitForSpace(Timeout.Infinite, cancellation.Token)
                : pair.Reader.WaitForData(Timeout.Infinite, cancellation.Token);
        });
        await started.WaitAsync();
        cancellation.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(
            () => wait.WaitAsync(TimeSpan.FromSeconds(5)));
        pair.Signal(space);
        (await pair.WaitAsync(space)).ShouldBeTrue();
    }

    [Fact]
    public async Task ReadyAsyncWaits_AfterWarmup_HaveNoManagedAllocation()
    {
        using var pair = new RingBufferPair();
        pair.Signal(false);
        for (int i = 0; i < 100; i++) await pair.Reader.WaitForDataAsync();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int ready = 0;
        for (int i = 0; i < 10000; i++)
            if (await pair.Reader.WaitForDataAsync()) ready++;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        ready.ShouldBe(10000);
        allocated.ShouldBe(0);
    }
}
