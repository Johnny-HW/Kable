namespace Kable.SharedMemory.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.SharedMemory.Memory;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class SharedMemorySafetyTests
{
    [Fact]
    public void SharedMemoryRingBuffer_WrapAround_GuaranteesCorrectSequenceAndZeroLoss()
    {
        string channel = "test_wrap_" + Guid.NewGuid().ToString("N")[..8];
        const int capacity = 1024; // small power of two to trigger multiple wraps

        using var serverBuffer = SharedMemoryRingBuffer.Create(channel, capacity);
        using var clientBuffer = SharedMemoryRingBuffer.Open(channel);

        byte[] chunk = new byte[300];
        byte[] readBuf = new byte[300];

        // Perform 20 writes of 300 bytes (6000 bytes total, wrapping buffer ~6 times)
        for (int i = 0; i < 20; i++)
        {
            Array.Fill(chunk, (byte)(i % 255));
            int written = serverBuffer.Write(chunk);
            written.ShouldBe(300);

            int read = clientBuffer.Read(readBuf);
            read.ShouldBe(300);

            readBuf.ShouldBe(chunk);
        }
    }

    [Fact]
    public void SharedMemoryRingBuffer_DisposedBuffer_ReleasesHandlesCleanly()
    {
        string channel = "test_disp_" + Guid.NewGuid().ToString("N")[..8];

        var serverBuffer = SharedMemoryRingBuffer.Create(channel, 1024);
        var clientBuffer = SharedMemoryRingBuffer.Open(channel);

        clientBuffer.Dispose();
        serverBuffer.Dispose();

        // Writing to disposed buffer should safely return 0 without throwing AccessViolationException
        serverBuffer.Write(new byte[10]).ShouldBe(0);
    }

    [Fact]
    public void SharedMemoryRingBuffer_BufferSaturation_WaitForSpaceReturnsFalseWhenFull()
    {
        string channel = "test_sat_" + Guid.NewGuid().ToString("N")[..8];
        const int capacity = 512;

        using var serverBuffer = SharedMemoryRingBuffer.Create(channel, capacity);
        using var clientBuffer = SharedMemoryRingBuffer.Open(channel);

        // Fill buffer to capacity
        byte[] fillData = new byte[capacity];
        int written = serverBuffer.Write(fillData);
        written.ShouldBe(capacity);

        // Next write should immediately return 0 without writing
        int overflowWrite = serverBuffer.Write(new byte[10]);
        overflowWrite.ShouldBe(0);

        // WaitForSpace with 50ms timeout should timeout (return false)
        bool hasSpace = serverBuffer.WaitForSpace(50);
        hasSpace.ShouldBeFalse();

        // Consumer reads 100 bytes
        byte[] drain = new byte[100];
        int read = clientBuffer.Read(drain);
        read.ShouldBe(100);

        // Now WaitForSpace should immediately succeed
        bool hasSpaceAfterDrain = serverBuffer.WaitForSpace(50);
        hasSpaceAfterDrain.ShouldBeTrue();
    }

    [Fact]
    public async Task SharedMemoryRingBuffer_ConcurrentReadWriteAndDispose_NeverThrowsAccessViolationOrCrashes()
    {
        // Stress test: Multiple threads writing and reading at high frequency
        // while Dispose is asynchronously called on another thread.
        for (int run = 0; run < 10; run++)
        {
            string channel = "test_race_" + Guid.NewGuid().ToString("N")[..8];
            var serverBuffer = SharedMemoryRingBuffer.Create(channel, 4096);
            var clientBuffer = SharedMemoryRingBuffer.Open(channel);

            using var cts = new CancellationTokenSource();
            var token = cts.Token;

            var writerTask = Task.Run(() =>
            {
                byte[] data = new byte[64];
                while (!token.IsCancellationRequested && !serverBuffer.IsClosed)
                {
                    try
                    {
                        serverBuffer.Write(data);
                    }
                    catch (ObjectDisposedException) { break; }
                }
            });

            var readerTask = Task.Run(() =>
            {
                byte[] readBuf = new byte[64];
                while (!token.IsCancellationRequested && !clientBuffer.IsClosed)
                {
                    try
                    {
                        clientBuffer.Read(readBuf);
                    }
                    catch (ObjectDisposedException) { break; }
                }
            });

            // Let them spin concurrently for a deterministic short burst (1..4ms)
            await Task.Delay(1 + (run % 4));

            // Concurrently dispose both buffers from test thread
            clientBuffer.Dispose();
            serverBuffer.Dispose();

            cts.Cancel();

            await Task.WhenAll(writerTask, readerTask);

            // Re-verify that subsequent accesses cleanly return 0
            serverBuffer.Write(new byte[10]).ShouldBe(0);
            clientBuffer.Read(new byte[10]).ShouldBe(0);
        }
    }

    [Theory]
    [InlineData(0L, 100L)]
    [InlineData(4096L, 0L)]
    [InlineData(long.MinValue, long.MaxValue)]
    public void SharedMemoryRingBuffer_CorruptedHeadTail_ReturnsZeroAndClosesWithoutOob(long corruptHead, long corruptTail)
    {
        string channel = "test_corrupt_" + Guid.NewGuid().ToString("N")[..8];
        const int capacity = 1024;

        using var serverBuffer = SharedMemoryRingBuffer.Create(channel, capacity);
        using var clientBuffer = SharedMemoryRingBuffer.Open(channel);

        using (var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(channel + "_mmf",
            System.IO.MemoryMappedFiles.MemoryMappedFileRights.ReadWrite))
        using (var accessor = mmf.CreateViewAccessor(0, 256))
        {
            accessor.Write(64, corruptHead);
            accessor.Write(128, corruptTail);
        }

        byte[] oversized = new byte[capacity * 2];
        serverBuffer.Write(oversized).ShouldBe(0);
        serverBuffer.IsClosed.ShouldBeTrue();
        clientBuffer.Read(oversized).ShouldBe(0);
        clientBuffer.IsClosed.ShouldBeTrue();
    }
}
