namespace Kable.Tests.Cases.Observability;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class DeviceTelemetryStreamTests
{
    [Fact]
    public async Task PublishAndSubscribe_WhenMessagesPublished_TransfersDataCleanly()
    {
        using var stream = new DeviceTelemetryStream<int>(bufferCapacity: 10);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        var consumerTask = Task.Run(async () =>
        {
            var received = new List<int>();
            await foreach (var item in stream.Subscribe(cts.Token))
            {
                received.Add(item);
                if (received.Count == 3) break;
            }
            return received;
        });

        while (stream.SubscriberCount == 0 && !cts.IsCancellationRequested)
        {
            await Task.Yield();
        }
        stream.SubscriberCount.ShouldBe(1);

        stream.Publish(10);
        stream.Publish(20);
        stream.Publish(30);

        var result = await consumerTask;
        result.ShouldBe(new[] { 10, 20, 30 });

        stream.SubscriberCount.ShouldBe(0);
    }

    [Fact]
    public void Publish_WithoutSubscribers_IsNonBlockingAndNoOp()
    {
        using var stream = new DeviceTelemetryStream<string>();
        stream.Publish("LostInEther");
        stream.SubscriberCount.ShouldBe(0);
    }
}
