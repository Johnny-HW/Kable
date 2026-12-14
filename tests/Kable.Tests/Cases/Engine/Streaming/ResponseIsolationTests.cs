namespace Kable.Tests.Cases.Engine.Streaming;

using Kable.Codecs;
using Kable.Engine;
using Kable.Tests.Fixtures;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ResponseIsolationTests
{
    [Fact]
    public async Task FullTelemetryStreamDoesNotDelayCommandReplyOrAlarm()
    {
        var link = new DesignLink();
        var signal = new TraceSignal();
        await using var session = new KableSession<string>(link, new AsciiLineCodec(), signal,
            sessionOptions: new KableSessionOptions<string> { InboundQueueCapacity = 1 });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await session.StartAsync(deadline.Token);
        await link.SendAsync("$DATA1\n$DATA2\n", deadline.Token);
        await signal.Streamed.Task.WaitAsync(deadline.Token);
        var pending = session.RequestAsync<string>("Q", TimeSpan.FromSeconds(1), deadline.Token).AsTask();
        await link.ReadRequestAsync(deadline.Token);
        await link.SendAsync("$ALARM:STOP\nREPLY\n", deadline.Token);
        (await pending).ShouldBe("REPLY");
        await using var alarm = session.GetAlarmsAsync(deadline.Token).GetAsyncEnumerator();
        (await alarm.MoveNextAsync()).ShouldBeTrue(); alarm.Current.ShouldBe("$ALARM:STOP");
        await using var stream = session.Stream.GetAsyncEnumerator(deadline.Token);
        (await stream.MoveNextAsync()).ShouldBeTrue(); stream.Current.ShouldBe("$DATA1");
        (await stream.MoveNextAsync()).ShouldBeTrue(); stream.Current.ShouldBe("$DATA2");
    }
}
