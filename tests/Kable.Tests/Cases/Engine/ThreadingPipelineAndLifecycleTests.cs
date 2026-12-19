namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Tests.Fixtures;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ThreadingPipelineAndLifecycleTests
{
    [Fact]
    public async Task StopAsync_ShouldGracefullyJoinAllInternalTasks_WithoutExceptions()
    {
        // Arrange
        var factory = new TestMemoryConnectionFactory();
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        var session = new KableSession<string>(factory, codec);

        await session.StartAsync();
        session.IsConnected.ShouldBeTrue();

        // Act
        var sw = Stopwatch.StartNew();
        await session.StopAsync();
        sw.Stop();

        // Assert
        session.IsConnected.ShouldBeFalse();
        sw.ElapsedMilliseconds.ShouldBeLessThan(2500, "StopAsync should gracefully join within timeout limit");
    }

    [Fact]
    public async Task ProducerConsumer_UnderHighThroughputBursts_DeliversAllMessagesInOrder()
    {
        // Arrange
        var factory = new TestMemoryConnectionFactory();
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        const int totalMessages = 1000;
        var received = new ConcurrentQueue<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var consumerTask = Task.Run(async () =>
        {
            await foreach (var item in session.GetStreamAsync(cts.Token))
            {
                received.Enqueue(item);
                if (received.Count == totalMessages) break;
            }
        });

        // Act: Fast producer writing directly to memory pipe
        for (int i = 0; i < totalMessages; i++)
        {
            await factory.Context.WriteAsciiLineAsync($"$MSG_{i:D4}", 0x0A);
        }

        await consumerTask.WaitAsync(TimeSpan.FromSeconds(4), cts.Token);

        // Assert
        received.Count.ShouldBe(totalMessages, "All messages through producer-consumer pipeline must be received");
        var receivedList = received.ToArray();
        for (int i = 0; i < totalMessages; i++)
        {
            receivedList[i].ShouldBe($"$MSG_{i:D4}");
        }
    }

    [Fact]
    public async Task TC_ENG_201_KableSession_DispatchQueueBackpressure_FullModeWaitSafe()
    {
        const int totalCount = 10200;
        var factory = new TestMemoryConnectionFactory();
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        await using var session = new KableSession<string>(
            factory,
            codec,
            new KableSessionOptions<string> { InboundQueueCapacity = 64, InboundDeliveryCapacity = totalCount });
        await session.StartAsync();

        // Start consumer before producer so bounded InboundQueueCapacity backpressure is exercised without startup overflow.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var consumerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int receivedCount = 0;
        var consumerTask = Task.Run(async () =>
        {
            await using var enumerator = session.GetStreamAsync(cts.Token).GetAsyncEnumerator(cts.Token);
            consumerReady.SetResult();
            while (await enumerator.MoveNextAsync())
            {
                receivedCount++;
                if (receivedCount == totalCount) break;
            }
        }, cts.Token);

        await consumerReady.Task.WaitAsync(cts.Token);

        var writeTask = Task.Run(async () =>
        {
            for (int i = 0; i < totalCount; i++)
            {
                await factory.Context.WriteAsciiLineAsync($"$DATA_{i:D5}", 0x0A);
            }
        }, cts.Token);

        await consumerTask;
        await writeTask;
        receivedCount.ShouldBe(totalCount);
    }

    [Fact]
    public async Task TC_ENG_202_KableSession_Disposed_OperationsThrowObjectDisposedException()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        // Complete disposal
        await session.DisposeAsync();

        // Calling operations on disposed session should fail immediately without deadlocking
        Func<Task> actSend = async () => await session.SendAsync("TEST_SEND");
        var exSend = await Should.ThrowAsync<Exception>(actSend);
        (exSend is ObjectDisposedException || exSend is DeviceDisconnectedException).ShouldBeTrue();

        Func<Task> actReq = async () => await session.RequestAsync<string>("TEST_REQ", TimeSpan.FromSeconds(2));
        var exReq = await Should.ThrowAsync<Exception>(actReq);
        (exReq is ObjectDisposedException || exReq is DeviceDisconnectedException).ShouldBeTrue();

        Func<Task> actUrgent = async () => await session.SendUrgentAsync("TEST_URGENT");
        var exUrgent = await Should.ThrowAsync<Exception>(actUrgent);
        (exUrgent is ObjectDisposedException || exUrgent is DeviceDisconnectedException).ShouldBeTrue();
    }
}

