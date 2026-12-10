namespace Kable.Tests.Transports;

using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Configuration;
using Kable.Extensions;
using Kable.Transports;
using Xunit;

[Collection("HardwareTransportTests")]
public sealed class TcpTransportOptionsTests
{
    [Fact]
    public void Defaults_MatchIndustrialSafeBaseline()
    {
        var options = new TcpTransportOptions();

        options.NoDelay.Should().BeTrue();
        options.ConnectTimeout.Should().Be(TimeSpan.Zero);
        options.EnableKeepAlive.Should().BeFalse();
        options.KeepAliveTime.Should().Be(TimeSpan.FromSeconds(5));
        options.KeepAliveInterval.Should().Be(TimeSpan.FromSeconds(1));
        options.KeepAliveRetryCount.Should().Be(3);
        options.ReceiveBufferSize.Should().BeNull();
        options.SendBufferSize.Should().BeNull();
        options.LingerOption.Should().BeNull();
        options.AddressFamily.Should().BeNull();
    }

    [Fact]
    public void EnableIndustrialKeepAlive_IsImmutableAndEnablesKeepAlive()
    {
        var original = new TcpTransportOptions();
        var enabled = original.EnableIndustrialKeepAlive();

        original.EnableKeepAlive.Should().BeFalse();
        enabled.EnableKeepAlive.Should().BeTrue();
        enabled.KeepAliveTime.Should().Be(TimeSpan.FromSeconds(5));
        enabled.KeepAliveInterval.Should().Be(TimeSpan.FromSeconds(1));
        enabled.KeepAliveRetryCount.Should().Be(3);

        var custom = original.EnableIndustrialKeepAlive(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(2),
            5);
        custom.EnableKeepAlive.Should().BeTrue();
        custom.KeepAliveTime.Should().Be(TimeSpan.FromSeconds(10));
        custom.KeepAliveInterval.Should().Be(TimeSpan.FromSeconds(2));
        custom.KeepAliveRetryCount.Should().Be(5);
    }

    [Fact]
    public void Snapshot_ClonesLingerOption_AndValidatesBounds()
    {
        var linger = new LingerOption(true, 4);
        var options = new TcpTransportOptions
        {
            LingerOption = linger,
            ReceiveBufferSize = 8192,
            SendBufferSize = 16384
        };

        var snap = options.Snapshot();
        linger.LingerTime = 99;

        snap.LingerOption.Should().NotBeNull();
        snap.LingerOption!.Enabled.Should().BeTrue();
        snap.LingerOption.LingerTime.Should().Be(4);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TcpTransportOptions { ConnectTimeout = TimeSpan.FromMilliseconds(-1) }.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TcpTransportOptions { EnableKeepAlive = true, KeepAliveTime = TimeSpan.Zero }.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TcpTransportOptions { EnableKeepAlive = true, KeepAliveInterval = TimeSpan.Zero }.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TcpTransportOptions { EnableKeepAlive = true, KeepAliveRetryCount = 0 }.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TcpTransportOptions { ReceiveBufferSize = 0 }.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TcpTransportOptions { SendBufferSize = -1 }.Snapshot());
    }

    [Fact]
    public void ApplyTo_AppliesNoDelayKeepAliveBuffersAndLinger()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var options = new TcpTransportOptions
        {
            NoDelay = false,
            ReceiveBufferSize = 32768,
            SendBufferSize = 32768,
            LingerOption = new LingerOption(true, 3)
        }.EnableIndustrialKeepAlive(TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(2), 4);

        options.ApplyTo(socket);

        socket.NoDelay.Should().BeFalse();
        socket.LingerState.Should().NotBeNull();
        socket.LingerState!.Enabled.Should().BeTrue();
        socket.LingerState.LingerTime.Should().Be(3);
        Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive)).Should().NotBe(0);
        Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime)).Should().Be(7);
        Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval)).Should().Be(2);
        Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount)).Should().Be(4);
    }

    [Fact]
    public async Task TcpConnectionFactory_WithOptions_ConnectsAndTransfersData()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var serverSocket = await listener.AcceptSocketAsync(cts.Token);
            var buffer = new byte[64];
            int read = await serverSocket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cts.Token);
            string req = Encoding.UTF8.GetString(buffer, 0, read);
            await serverSocket.SendAsync(Encoding.UTF8.GetBytes("ACK:" + req + "\n").AsMemory(), SocketFlags.None, cts.Token);
            await Task.Delay(Timeout.Infinite, cts.Token);
        }, cts.Token);

        try
        {
            var options = new TcpTransportOptions
            {
                ConnectTimeout = TimeSpan.FromSeconds(2),
                AddressFamily = AddressFamily.InterNetwork,
                ReceiveBufferSize = 16384,
                SendBufferSize = 16384
            }.EnableIndustrialKeepAlive();

            await using var session = new KableClientBuilder<string>()
                .UseTcp("127.0.0.1", port, options)
                .UseCodec(new AsciiLineCodec(delimiter: 0x0A))
                .Build();

            await session.StartAsync(cts.Token);
            string reply = await session.RequestAsync<string>("HELLO", TimeSpan.FromSeconds(2), cts.Token);
            reply.Should().Be("ACK:HELLO");
        }
        finally
        {
            cts.Cancel();
            try { await serverTask; }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
            listener.Stop();
        }
    }

    [Fact]
    public void KableDeviceOptions_TcpKeepAliveProperties_MapToTcpTransportOptions()
    {
        var deviceOptions = new KableDeviceOptions
        {
            Transport = "Tcp",
            Host = "127.0.0.1",
            Port = 9100,
            ConnectTimeoutMs = 2500,
            TcpNoDelay = false,
            EnableTcpKeepAlive = true,
            TcpKeepAliveTimeMs = 8000,
            TcpKeepAliveIntervalMs = 1500,
            TcpKeepAliveRetryCount = 5
        };

        var tcp = deviceOptions.ToTcpTransportOptions(deviceOptions.ConnectTimeoutMs);
        tcp.NoDelay.Should().BeFalse();
        tcp.ConnectTimeout.Should().Be(TimeSpan.FromMilliseconds(2500));
        tcp.EnableKeepAlive.Should().BeTrue();
        tcp.KeepAliveTime.Should().Be(TimeSpan.FromMilliseconds(8000));
        tcp.KeepAliveInterval.Should().Be(TimeSpan.FromMilliseconds(1500));
        tcp.KeepAliveRetryCount.Should().Be(5);

        var session = new KableClientBuilder<string>()
            .UseOptions(deviceOptions)
            .UseCodec(new AsciiLineCodec())
            .Build();
        session.Should().NotBeNull();
    }
}
