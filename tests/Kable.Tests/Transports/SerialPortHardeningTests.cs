namespace Kable.Tests.Transports;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Configuration;
using Kable.Core;
using Kable.Exceptions;
using Kable.Extensions;
using Kable.Transports;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class SerialPortHardeningTests
{
    [Fact]
    public void SerialPortOptions_Defaults_HaveDtrAndRtsDisabled()
    {
        var options = new SerialPortOptions();

        options.PortName.Should().Be("COM1");
        options.BaudRate.Should().Be(9600);
        options.Parity.Should().Be(Parity.None);
        options.DataBits.Should().Be(8);
        options.StopBits.Should().Be(StopBits.One);
        options.DtrEnable.Should().BeFalse();
        options.RtsEnable.Should().BeFalse();
        options.Handshake.Should().Be(Handshake.None);
        options.DiscardBuffersOnOpen.Should().BeTrue();
        options.ReadBufferSize.Should().BeNull();
        options.WriteBufferSize.Should().BeNull();
        options.ReconnectCooldown.Should().Be(TimeSpan.Zero);
        options.AbortOnSerialError.Should().BeFalse();
        options.OnSerialError.Should().BeNull();
        options.TimeProvider.Should().BeNull();
    }

    [Fact]
    public void CreateSerialPort_AppliesDefaultsWithDtrAndRtsDisabled()
    {
        var options = new SerialPortOptions
        {
            PortName = "COM7",
            BaudRate = 115200,
            Parity = Parity.Even,
            DataBits = 7,
            StopBits = StopBits.Two,
            Handshake = Handshake.RequestToSend,
            ReadBufferSize = 8192,
            WriteBufferSize = 4096
        };

        using var port = SerialPortConnectionFactory.CreateSerialPort(options);
        port.PortName.Should().Be("COM7");
        port.BaudRate.Should().Be(115200);
        port.Parity.Should().Be(Parity.Even);
        port.DataBits.Should().Be(7);
        port.StopBits.Should().Be(StopBits.Two);
        port.DtrEnable.Should().BeFalse();
        port.RtsEnable.Should().BeFalse();
        port.Handshake.Should().Be(Handshake.RequestToSend);
        port.ReadBufferSize.Should().Be(8192);
        port.WriteBufferSize.Should().Be(4096);
    }

    [Fact]
    public async Task ConnectAsync_DiscardBuffersOnOpen_CallsDiscardAfterOpenOnlyWhenEnabled()
    {
        var events = new List<string>();
        var factoryEnabled = new SerialPortConnectionFactory(
            new SerialPortOptions { PortName = "COM3", DiscardBuffersOnOpen = true },
            _ => new FakeSerialTarget(events));

        await using (await factoryEnabled.ConnectAsync())
        {
            events.Should().Equal("Open", "DiscardIn", "DiscardOut");
        }

        events.Clear();
        var factoryDisabled = new SerialPortConnectionFactory(
            new SerialPortOptions { PortName = "COM3", DiscardBuffersOnOpen = false },
            _ => new FakeSerialTarget(events));

        await using (await factoryDisabled.ConnectAsync())
        {
            events.Should().Equal("Open");
        }
    }

    [Fact]
    public async Task ErrorReceived_InvokesCallback_AndAbortsOnlyWhenConfigured()
    {
        var observed = new List<SerialError>();
        using var port1 = new SerialPort("COM1");
        using var stream1 = new MemoryStream();
        await using var noAbortCtx = new SerialPortConnectionContext(
            port1,
            stream1,
            ownsStream: false,
            new SerialPortOptions { AbortOnSerialError = false, OnSerialError = observed.Add });

        noAbortCtx.HandleSerialError(SerialError.Frame);
        observed.Should().Equal(SerialError.Frame);
        noAbortCtx.ConnectionClosed.IsCancellationRequested.Should().BeFalse();

        using var port2 = new SerialPort("COM2");
        using var stream2 = new MemoryStream();
        var abortCtx = new SerialPortConnectionContext(
            port2,
            stream2,
            ownsStream: false,
            new SerialPortOptions { AbortOnSerialError = true, OnSerialError = observed.Add });

        abortCtx.HandleSerialError(SerialError.RXOver);
        observed.Should().Equal(SerialError.Frame, SerialError.RXOver);
        abortCtx.ConnectionClosed.IsCancellationRequested.Should().BeTrue();
        await abortCtx.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(SurpriseRemovalExceptions))]
    public async Task StreamErrors_AreNormalizedToDeviceDisconnectedException(Exception fault)
    {
        using var port = new SerialPort("COM1");
        using var faultingStream = new FaultingStream(fault);
        await using var context = new SerialPortConnectionContext(port, faultingStream, ownsStream: false);

        Func<Task> readAct = async () => await context.Input.ReadAsync();
        var readEx = (await readAct.Should().ThrowAsync<DeviceDisconnectedException>()).Which;
        readEx.InnerException.Should().BeSameAs(fault);

        Func<Task> writeAct = async () => await context.Output.WriteAsync(new byte[] { 0x01, 0x02 });
        var writeEx = (await writeAct.Should().ThrowAsync<DeviceDisconnectedException>()).Which;
        writeEx.InnerException.Should().BeSameAs(fault);
    }

    [Fact]
    public async Task StreamErrors_CancellationIsNotMaskedAsDisconnect()
    {
        using var port = new SerialPort("COM1");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var faultingStream = new FaultingStream(new OperationCanceledException(cts.Token));
        await using var context = new SerialPortConnectionContext(port, faultingStream, ownsStream: false);

        Func<Task> readAct = async () => await context.Input.ReadAsync(cts.Token);
        await readAct.Should().ThrowAsync<OperationCanceledException>();
    }

    public static IEnumerable<object[]> SurpriseRemovalExceptions()
    {
        yield return [new IOException("The I/O operation has been aborted.")];
        yield return [new UnauthorizedAccessException("Access to the port is denied.")];
        yield return [new ObjectDisposedException("SerialStream")];
        yield return [new InvalidOperationException("The port is closed.")];
    }

    [Fact]
    public async Task ReconnectCooldown_WithFakeTimeProvider_WaitsRemainingCooldownAfterClose()
    {
        var clock = new FakeTimeProvider();
        int openCount = 0;
        var factory = new SerialPortConnectionFactory(
            new SerialPortOptions
            {
                PortName = "COM5",
                ReconnectCooldown = TimeSpan.FromSeconds(5),
                TimeProvider = clock
            },
            _ =>
            {
                openCount++;
                return new FakeSerialTarget([]);
            });

        var first = await factory.ConnectAsync();
        openCount.Should().Be(1);
        await first.DisposeAsync();

        clock.Advance(TimeSpan.FromSeconds(2));
        var secondTask = factory.ConnectAsync().AsTask();
        await Task.Yield();
        secondTask.IsCompleted.Should().BeFalse();
        openCount.Should().Be(1);

        clock.Advance(TimeSpan.FromSeconds(2.9));
        await Task.Yield();
        secondTask.IsCompleted.Should().BeFalse();

        clock.Advance(TimeSpan.FromSeconds(0.1));
        await using var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(2));
        openCount.Should().Be(2);

        await second.DisposeAsync();
        using var cts = new CancellationTokenSource();
        var thirdTask = factory.ConnectAsync(cts.Token).AsTask();
        await Task.Yield();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thirdTask.WaitAsync(TimeSpan.FromSeconds(2)));
        openCount.Should().Be(2);
    }

    [Fact]
    public void KableDeviceOptions_SerialDefaults_HaveDtrAndRtsDisabled_AndBuildSession()
    {
        var deviceOptions = new KableDeviceOptions
        {
            Transport = "Serial",
            PortName = "COM8",
            BaudRate = 57600,
            Handshake = "XOnXOff",
            ReconnectCooldownMs = 500,
            AbortOnSerialError = true
        };

        deviceOptions.DtrEnable.Should().BeFalse();
        deviceOptions.RtsEnable.Should().BeFalse();
        deviceOptions.DiscardBuffersOnOpen.Should().BeTrue();
        deviceOptions.GetHandshake().Should().Be(Handshake.XOnXOff);

        var serialOptions = deviceOptions.ToSerialPortOptions();
        serialOptions.DtrEnable.Should().BeFalse();
        serialOptions.RtsEnable.Should().BeFalse();
        serialOptions.Handshake.Should().Be(Handshake.XOnXOff);
        serialOptions.ReconnectCooldown.Should().Be(TimeSpan.FromMilliseconds(500));
        serialOptions.AbortOnSerialError.Should().BeTrue();

        var session = new KableClientBuilder<string>()
            .UseSerialPort(serialOptions)
            .UseCodec(new AsciiLineCodec())
            .Build();
        session.Should().NotBeNull();
    }

    private sealed class FakeSerialTarget(List<string> events) : SerialPortConnectionFactory.ISerialPortSessionTarget
    {
        public void Open() => events.Add("Open");
        public void DiscardInBuffer() => events.Add("DiscardIn");
        public void DiscardOutBuffer() => events.Add("DiscardOut");
        public IConnectionContext CreateContext(SerialPortOptions options, Action onClosed)
            => new SerialPortConnectionContext(new SerialPort(options.PortName), new MemoryStream(), ownsStream: true, options, onClosed);
        public void Release() { }
        public void Dispose() { }
    }

    private sealed class FaultingStream(Exception fault) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() => throw fault;
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.FromException(fault);
        public override int Read(byte[] buffer, int offset, int count) => throw fault;
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromException<int>(fault);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException<int>(fault);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw fault;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromException(fault);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException(fault);
    }
}
