namespace Kable.SharedMemory.Tests.Memory;

using Common.Testing.Async;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class RingBufferRaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publication_RacingWaitRegistration_NeverLosesReadiness(bool space)
    {
        for (int iteration = 0; iteration < 300; iteration++)
        {
            using var pair = new RingBufferPair();
            pair.Prepare(space);
            var start = new AsyncTestSignal();
            Task producer = Task.Run(async () => { await start.WaitAsync(); pair.Signal(space); });
            start.Set();
            Task<bool> wait = pair.WaitAsync(space).AsTask();
            (await wait.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
            await producer;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignalCancellationAndDispose_UnderRace_AlwaysFinishesSafely(bool space)
    {
        for (int iteration = 0; iteration < 200; iteration++)
        {
            using var pair = new RingBufferPair();
            pair.Prepare(space);
            using var cancellation = new CancellationTokenSource();
            Task<bool> wait = pair.WaitAsync(space, ct: cancellation.Token).AsTask();
            await Task.WhenAll(
                Task.Run(() => pair.Signal(space)),
                Task.Run(() => cancellation.Cancel()),
                Task.Run(() => pair.DisposeWaiter(space)));
            try
            {
                (await wait.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
            }
            catch (OperationCanceledException error)
            {
                error.CancellationToken.ShouldBe(cancellation.Token);
            }
        }
    }

    [Fact]
    public async Task PointerQueriesAndDispose_ConcurrentAccess_KeepMemoryAliveUntilAccessEnds()
    {
        for (int iteration = 0; iteration < 100; iteration++)
        {
            using var pair = new RingBufferPair();
            var started = new AsyncTestSignal();
            Task access = Task.Run(() =>
            {
                started.Set();
                for (int i = 0; i < 1000; i++)
                {
                    _ = pair.Writer.IsClosed;
                    pair.Writer.Write(new byte[] { 1 });
                    pair.Reader.Read(new byte[1]);
                }
            });
            await started.WaitAsync();
            pair.Writer.Dispose();
            pair.Reader.Dispose();
            await access.WaitAsync(TimeSpan.FromSeconds(5));
            pair.Writer.IsClosed.ShouldBeTrue();
            pair.Writer.Write(new byte[1]).ShouldBe(0);
            pair.Reader.Read(new byte[1]).ShouldBe(0);
            pair.Writer.Close();
            pair.Reader.Close();
        }
    }
}
