namespace Kable.Gem300.Tests.Soak;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Engine;
using Kable.Gem300.Tests.Acceptance;
using Kable.Hsms;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Transports;
using Xunit;

public sealed class HsmsRealSocketReconnectTests
{
    [Theory]
    [InlineData(12, false)]
    [InlineData(15, true)]
    public async Task HsmsLoopback_ReconnectStormAndLinktestStress_SucceedsWithoutSessionLeak(
        int cycles,
        bool useAbruptSocketAbort)
    {
        var serverErrors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        int selectedCount = 0;
        int disconnectedCount = 0;

        var serverOptions = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(5),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            AutoReplyLinktest = true
        };

        await using var server = new HsmsServer(serverOptions);
        server.SessionSelected += (_, _) => Interlocked.Increment(ref selectedCount);
        server.SessionDisconnected += (_, _) => Interlocked.Increment(ref disconnectedCount);
        server.ProtocolError += (_, e) => serverErrors.Enqueue(e);
        server.PrimaryMessageReceived += async (_, args) =>
        {
            if (args.Message.Header.Stream == 1 && args.Message.Header.Function == 1)
            {
                await server.ReplyAsync(
                    args.Session,
                    args.Message,
                    SecsItem.L(SecsItem.A("SOAK-HSMS"), SecsItem.A("1.0")));
            }
        };

        await server.StartAsync();

        for (int i = 0; i < cycles; i++)
        {
            var tcpFactory = new AbortableTcpConnectionFactory(
                "127.0.0.1",
                server.Port,
                new TcpTransportOptions { ConnectTimeout = TimeSpan.FromSeconds(5) });
            var session = new KableSession<HsmsMessage>(
                tcpFactory,
                new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5)));

            var clientOptions = new HsmsOptions
            {
                Host = "127.0.0.1",
                Port = server.Port,
                SessionId = 10,
                T3ReplyTimeout = TimeSpan.FromSeconds(5),
                T5ConnectSeparation = TimeSpan.Zero,
                T6ControlTimeout = TimeSpan.FromSeconds(5),
                T7NotSelectedTimeout = TimeSpan.FromSeconds(5),
                T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
                LinktestInterval = TimeSpan.FromMilliseconds(40)
            };

            var clientErrors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
            await using var client = new HsmsClient(session, clientOptions);
            client.ProtocolError += (_, e) => clientErrors.Enqueue(e);

            await client.ConnectAsync();
            client.IsSelected.Should().BeTrue();

            await client.LinktestAsync();

            HsmsMessage? s1f2 = await client.SendPrimaryAsync(1, 1, body: null, replyExpected: true);
            s1f2.Should().NotBeNull();
            SecsItem? body = s1f2!.DecodeBody();
            body.Should().NotBeNull();
            body![0].GetString().Should().Be("SOAK-HSMS");

            if (i % 3 == 0)
            {
                await Task.Delay(55);
                await client.LinktestAsync();
            }

            if (useAbruptSocketAbort)
            {
                tcpFactory.AbortActiveConnection($"Storm abort cycle {i}");
            }
            else
            {
                await client.DisconnectAsync();
            }

            await Gem300AcceptancePair.WaitUntilAsync(() => server.ActiveSessionCount == 0, TimeSpan.FromSeconds(5));
            clientErrors.Should().BeEmpty();
        }

        Volatile.Read(ref selectedCount).Should().Be(cycles);
        Volatile.Read(ref disconnectedCount).Should().Be(cycles);
        server.ActiveSessionCount.Should().Be(0);
        serverErrors.Should().BeEmpty();

        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }
}
