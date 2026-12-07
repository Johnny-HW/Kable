namespace Kable.Tests.Cases.Engine;

using System.Reflection;
using Kable.Codecs;
using Kable.Engine;
using Kable.Engine.Outbound;
using Kable.Tests.Fixtures;
using Xunit;

public sealed class OutboundWaitLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedSends_CompleteCleanly_AndObserveOutboundQueueCompletionOnStop(bool urgent)
    {
        var factory = new TestMemoryConnectionFactory();
        await using var session = new KableSession<string>(factory, new AsciiLineCodec(delimiter: 0x0A));
        var queue = GetOutboundQueue(session);
        await session.StartAsync();

        for (int i = 0; i < 32; i++)
        {
            if (urgent) await session.SendUrgentAsync("STOP").AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            else await session.SendAsync("SEND").AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            var read = await factory.Context.RemoteRead.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(read.Buffer.IsEmpty);
            factory.Context.RemoteRead.AdvanceTo(read.Buffer.End);
        }

        await session.StopAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(queue.IsCompleted);
        var waitTask = queue.WaitToReadAsync();
        Assert.True(waitTask.IsCompletedSuccessfully);
        Assert.False(await waitTask);
    }

    private static OutboundQueue<string> GetOutboundQueue(KableSession<string> session)
    {
        var field = typeof(KableSession<string>).GetField("_outboundQueue", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (OutboundQueue<string>)field.GetValue(session)!;
    }
}
