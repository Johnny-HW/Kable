namespace Kable.SharedMemory.Tests;

using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.SharedMemory.Waveform;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class WaveformLifetimeTests
{
    [Fact]
    public void Create_ZeroCapacity_IsRejected()
    {
        Should.Throw<ArgumentException>(() => SharedMemoryWaveformBuffer.Create(Guid.NewGuid().ToString("N"), 0));
    }

    [Fact]
    public void Create_DuplicateName_CannotResetExistingData()
    {
        string name = Guid.NewGuid().ToString("N");
        using var buffer = SharedMemoryWaveformBuffer.Create(name, 8);
        buffer.TryWrite(new WaveformSample(1, 42));
        var error = Should.Throw<IOException>(() => SharedMemoryWaveformBuffer.Create(name, 8));
        error.Message.ShouldContain(name);
        error.Message.ShouldContain("initialization stopped");
        error.Message.ShouldContain("Open");
        error.Data["ErrorCode"].ShouldBe("DUPLICATE_WAVEFORM_BUFFER");
        error.InnerException.ShouldBeOfType<IOException>();
        using var reader = SharedMemoryWaveformBuffer.Open(name);
        reader.TryRead(out var sample).ShouldBeTrue();
        sample.Value.ShouldBe(42);
    }

    [Fact]
    public void Operations_AfterDispose_ThrowBeforePointerAccess()
    {
        var buffer = SharedMemoryWaveformBuffer.Create(Guid.NewGuid().ToString("N"), 8);
        buffer.Dispose();
        buffer.Dispose();
        Should.Throw<ObjectDisposedException>(() => buffer.TryRead(out _));
        Should.Throw<ObjectDisposedException>(() => buffer.TryWrite(new WaveformSample(1, 1)));
        Should.Throw<ObjectDisposedException>(() => buffer.Close());
        Should.Throw<ObjectDisposedException>(() => buffer.IsClosed);
    }

    [Fact]
    public async Task Dispose_PendingWaiter_WakesWaiter()
    {
        var buffer = SharedMemoryWaveformBuffer.Create(Guid.NewGuid().ToString("N"), 8);
        var wait = Task.Run(() =>
        {
            try { buffer.WaitForData(Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        });
        buffer.Dispose();
        await wait.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Dispose_ConcurrentOperation_CannotReleaseMemoryDuringOperation()
    {
        var buffer = SharedMemoryWaveformBuffer.Create(Guid.NewGuid().ToString("N"), 8);
        var started = new AsyncTestSignal();
        var writer = Task.Run(() =>
        {
            started.Set();
            try
            {
                for (int i = 0; i < 100000; i++)
                {
                    buffer.WriteBatch(new WaveformSample[] { new(1, i) });
                    buffer.ReadBatch(new WaveformSample[1]);
                }
            }
            catch (ObjectDisposedException) { }
        });
        await started.WaitAsync(TimeSpan.FromSeconds(5));
        buffer.Dispose();
        await writer.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WaitForData_IgnoresStaleSignal_WhenBufferIsEmpty()
    {
        string name = Guid.NewGuid().ToString("N");
        using var buffer = SharedMemoryWaveformBuffer.Create(name, 8);
        buffer.TryWrite(new WaveformSample(1, 3.14)).ShouldBeTrue();
        buffer.TryRead(out _).ShouldBeTrue();

        // _dataEvent still had a pending AutoReset signal from TryWrite; WaitForData must re-check Head > Tail.
        buffer.WaitForData(40).ShouldBeFalse();
    }

    [Fact]
    public async Task WaitForData_ConcurrentDisposeStress_CompletesCleanlyWithoutHandleErrors()
    {
        for (int i = 0; i < 20; i++)
        {
            var buffer = SharedMemoryWaveformBuffer.Create(Guid.NewGuid().ToString("N"), 8);
            var entered = new AsyncTestSignal();
            var waiter = Task.Run(() =>
            {
                entered.Set();
                try { buffer.WaitForData(Timeout.Infinite); }
                catch (ObjectDisposedException) { }
            });
            await entered.WaitAsync(TimeSpan.FromSeconds(5));
            buffer.Dispose();
            await waiter.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData(0L, 100L)]
    [InlineData(1024L, 0L)]
    [InlineData(long.MinValue, long.MaxValue)]
    public void CorruptedHeadTail_ReturnsFalseOrZeroAndClosesBuffer(long corruptHead, long corruptTail)
    {
        string name = "wave_corrupt_" + Guid.NewGuid().ToString("N")[..8];
        using var buffer = SharedMemoryWaveformBuffer.Create(name, 16);

        using (var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name + "_wave_mmf",
            System.IO.MemoryMappedFiles.MemoryMappedFileRights.ReadWrite))
        using (var accessor = mmf.CreateViewAccessor(0, 256))
        {
            accessor.Write(64, corruptHead);
            accessor.Write(128, corruptTail);
        }

        buffer.TryWrite(new WaveformSample(1, 1.0)).ShouldBeFalse();
        buffer.IsClosed.ShouldBeTrue();
        buffer.WriteBatch(new WaveformSample[] { new(1, 2.0) }).ShouldBe(0);
        buffer.TryRead(out _).ShouldBeFalse();
        buffer.ReadBatch(new WaveformSample[4]).ShouldBe(0);
    }

    [Fact]
    public void Create_PreExistingEventObject_FailsWithDuplicateEventError()
    {
        string name = "wave_ev_" + Guid.NewGuid().ToString("N")[..8];
        using var existing = new EventWaitHandle(false, EventResetMode.AutoReset, name + "_wave_evt");

        var error = Should.Throw<IOException>(() => SharedMemoryWaveformBuffer.Create(name, 8));
        error.Data["ErrorCode"].ShouldBe("DUPLICATE_WAVEFORM_EVENT");
    }
}
