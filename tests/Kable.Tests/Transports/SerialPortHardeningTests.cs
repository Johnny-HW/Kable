namespace Kable.Tests.Transports;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Configuration;
using Kable.Core;
using Kable.Exceptions;
using Kable.Extensions;
using Kable.Transports;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SerialPortHardeningTests
{
    [Fact]
    public void SerialPortOptions_Defaults_HaveDtrAndRtsDisabled()
    {
        var options = new SerialPortOptions();

        options.PortName.ShouldBe("COM1");
        options.BaudRate.ShouldBe(9600);
        options.Parity.ShouldBe(Parity.None);
        options.DataBits.ShouldBe(8);
        options.StopBits.ShouldBe(StopBits.One);
        options.DtrEnable.ShouldBeFalse();
        options.RtsEnable.ShouldBeFalse();
        options.Handshake.ShouldBe(Handshake.None);
        options.DiscardBuffersOnOpen.ShouldBeTrue();
        options.ReadBufferSize.ShouldBeNull();
        options.WriteBufferSize.ShouldBeNull();
        options.ReconnectCooldown.ShouldBe(TimeSpan.Zero);
        options.AbortOnSerialError.ShouldBeFalse();
        options.OnSerialError.ShouldBeNull();
        options.TimeProvider.ShouldBeNull();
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
        port.PortName.ShouldBe("COM7");
        port.BaudRate.ShouldBe(115200);
        port.Parity.ShouldBe(Parity.Even);
        port.DataBits.ShouldBe(7);
        port.StopBits.ShouldBe(StopBits.Two);
        port.DtrEnable.ShouldBeFalse();
        port.RtsEnable.ShouldBeFalse();
        port.Handshake.ShouldBe(Handshake.RequestToSend);
        port.ReadBufferSize.ShouldBe(8192);
        port.WriteBufferSize.ShouldBe(4096);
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
            events.ShouldBe(new[] { "Open", "DiscardIn", "DiscardOut" });
        }

        events.Clear();
        var factoryDisabled = new SerialPortConnectionFactory(
            new SerialPortOptions { PortName = "COM3", DiscardBuffersOnOpen = false },
            _ => new FakeSerialTarget(events));

        await using (await factoryDisabled.ConnectAsync())
        {
            events.ShouldBe(new[] { "Open" });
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
        observed.ShouldBe(new[] { SerialError.Frame });
        noAbortCtx.ConnectionClosed.IsCancellationRequested.ShouldBeFalse();

        using var port2 = new SerialPort("COM2");
        using var stream2 = new MemoryStream();
        var abortCtx = new SerialPortConnectionContext(
            port2,
            stream2,
            ownsStream: false,
            new SerialPortOptions { AbortOnSerialError = true, OnSerialError = observed.Add });

        abortCtx.HandleSerialError(SerialError.RXOver);
        observed.ShouldBe(new[] { SerialError.Frame, SerialError.RXOver });
        abortCtx.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();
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
        var readEx = await Should.ThrowAsync<DeviceDisconnectedException>(readAct);
        readEx.InnerException.ShouldBeSameAs(fault);

        Func<Task> writeAct = async () => await context.Output.WriteAsync(new byte[] { 0x01, 0x02 });
        var writeEx = await Should.ThrowAsync<DeviceDisconnectedException>(writeAct);
        writeEx.InnerException.ShouldBeSameAs(fault);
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
        await Should.ThrowAsync<OperationCanceledException>(readAct);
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
        openCount.ShouldBe(1);
        await first.DisposeAsync();

        clock.Advance(TimeSpan.FromSeconds(2));
        var secondTask = factory.ConnectAsync().AsTask();
        await Task.Yield();
        secondTask.IsCompleted.ShouldBeFalse();
        openCount.ShouldBe(1);

        clock.Advance(TimeSpan.FromSeconds(2.9));
        await Task.Yield();
        secondTask.IsCompleted.ShouldBeFalse();

        clock.Advance(TimeSpan.FromSeconds(0.1));
        await using var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(2));
        openCount.ShouldBe(2);

        await second.DisposeAsync();
        using var cts = new CancellationTokenSource();
        var thirdTask = factory.ConnectAsync(cts.Token).AsTask();
        await Task.Yield();
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => thirdTask.WaitAsync(TimeSpan.FromSeconds(2)));
        openCount.ShouldBe(2);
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

        deviceOptions.DtrEnable.ShouldBeFalse();
        deviceOptions.RtsEnable.ShouldBeFalse();
        deviceOptions.DiscardBuffersOnOpen.ShouldBeTrue();
        deviceOptions.GetHandshake().ShouldBe(Handshake.XOnXOff);

        var serialOptions = deviceOptions.ToSerialPortOptions();
        serialOptions.DtrEnable.ShouldBeFalse();
        serialOptions.RtsEnable.ShouldBeFalse();
        serialOptions.Handshake.ShouldBe(Handshake.XOnXOff);
        serialOptions.ReconnectCooldown.ShouldBe(TimeSpan.FromMilliseconds(500));
        serialOptions.AbortOnSerialError.ShouldBeTrue();

        var session = new KableClientBuilder<string>()
            .UseSerialPort(serialOptions)
            .UseCodec(new AsciiLineCodec())
            .Build();
        session.ShouldNotBeNull();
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
