namespace Kable.Transport.SerialPortStream.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Core;
using Kable.Exceptions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using RJCP.IO.Ports;
using RJCP.IO.Ports.Serial;
using Xunit;

public sealed class SerialPortStreamConnectionTests
{
    [Fact]
    public async Task ConnectAsync_DiscardBuffersOnOpen_CallsDiscardAfterOpenOnlyWhenEnabled()
    {
        var events = new List<string>();
        var factoryEnabled = new SerialPortStreamConnectionFactory(
            new SerialPortStreamOptions { PortName = "COM3", DiscardBuffersOnOpen = true },
            _ => new FakeSerialStreamTarget(events));

        await using (await factoryEnabled.ConnectAsync())
        {
            events.Should().Equal("Open", "DiscardIn", "DiscardOut");
        }

        events.Clear();
        var factoryDisabled = new SerialPortStreamConnectionFactory(
            new SerialPortStreamOptions { PortName = "COM3", DiscardBuffersOnOpen = false },
            _ => new FakeSerialStreamTarget(events));

        await using (await factoryDisabled.ConnectAsync())
        {
            events.Should().Equal("Open");
        }
    }

    [Fact]
    public async Task ErrorReceived_InvokesCallback_AndAbortsOnlyWhenConfigured()
    {
        var observed = new List<SerialError>();
        using var port1 = new SerialPortStream("COM1");
        using var stream1 = new MemoryStream();
        await using var noAbortCtx = new SerialPortStreamConnectionContext(
            port1,
            stream1,
            ownsStream: false,
            new SerialPortStreamOptions { AbortOnSerialError = false, OnSerialError = observed.Add });

        noAbortCtx.HandleSerialError(SerialError.Frame);
        observed.Should().Equal(SerialError.Frame);
        noAbortCtx.ConnectionClosed.IsCancellationRequested.Should().BeFalse();

        using var port2 = new SerialPortStream("COM2");
        using var stream2 = new MemoryStream();
        var abortCtx = new SerialPortStreamConnectionContext(
            port2,
            stream2,
            ownsStream: false,
            new SerialPortStreamOptions { AbortOnSerialError = true, OnSerialError = observed.Add });

        abortCtx.HandleSerialError(SerialError.RXOver);
        observed.Should().Equal(SerialError.Frame, SerialError.RXOver);
        abortCtx.ConnectionClosed.IsCancellationRequested.Should().BeTrue();
        await abortCtx.DisposeAsync();
    }

    [Fact]
    public async Task NativeErrorReceivedEvent_PropagatesAndUnsubscribesOnDispose()
    {
        using var buffer = new SerialBuffer(true);
        var native = CreateFakeNativeSerial("COM6", buffer);
        using var port = new SerialPortStream(native);
        var observed = new List<SerialError>();
        var callbackReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var stream = new MemoryStream();
        var ctx = new SerialPortStreamConnectionContext(
            port,
            stream,
            ownsStream: false,
            new SerialPortStreamOptions
            {
                AbortOnSerialError = true,
                OnSerialError = err =>
                {
                    observed.Add(err);
                    callbackReceived.TrySetResult(true);
                }
            });

        native.ErrorReceived += Raise.Event<EventHandler<SerialErrorReceivedEventArgs>>(
            native,
            new SerialErrorReceivedEventArgs(SerialError.RXParity));

        await callbackReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
        observed.Should().Equal(SerialError.RXParity);
        ctx.ConnectionClosed.IsCancellationRequested.Should().BeTrue();

        await ctx.DisposeAsync();

        // After DisposeAsync, firing ErrorReceived again must not invoke callback (unsubscribed).
        native.ErrorReceived += Raise.Event<EventHandler<SerialErrorReceivedEventArgs>>(
            native,
            new SerialErrorReceivedEventArgs(SerialError.Overrun));
        await Task.Delay(50);
        observed.Should().Equal(SerialError.RXParity);
    }

    [Theory]
    [MemberData(nameof(SurpriseRemovalExceptions))]
    public async Task StreamErrors_AreNormalizedToDeviceDisconnectedException(Exception fault)
    {
        using var port = new SerialPortStream("COM1");
        using var faultingStream = new FaultingStream(fault);
        await using var context = new SerialPortStreamConnectionContext(port, faultingStream, ownsStream: false);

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
        using var port = new SerialPortStream("COM1");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var faultingStream = new FaultingStream(new OperationCanceledException(cts.Token));
        await using var context = new SerialPortStreamConnectionContext(port, faultingStream, ownsStream: false);

        Func<Task> readAct = async () => await context.Input.ReadAsync(cts.Token);
        await readAct.Should().ThrowAsync<OperationCanceledException>();
    }

    public static IEnumerable<object[]> SurpriseRemovalExceptions()
    {
        yield return [new IOException("The I/O operation has been aborted.")];
        yield return [new UnauthorizedAccessException("Access to the port is denied.")];
        yield return [new ObjectDisposedException("SerialPortStream")];
        yield return [new InvalidOperationException("The port is closed.")];
    }

    [Fact]
    public async Task ReconnectCooldown_WithFakeTimeProvider_WaitsRemainingCooldownAfterClose()
    {
        var clock = new FakeTimeProvider();
        int openCount = 0;
        var factory = new SerialPortStreamConnectionFactory(
            new SerialPortStreamOptions
            {
                PortName = "COM5",
                ReconnectCooldown = TimeSpan.FromSeconds(5),
                TimeProvider = clock
            },
            _ =>
            {
                openCount++;
                return new FakeSerialStreamTarget([]);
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
    public async Task ConnectAsync_CanceledWhileOpenPending_DisposesLateConnection()
    {
        var openGate = new TaskCompletionSource<IConnectionContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateConnection = new FakeCancelableConnectionContext(disposedTcs);

        var factory = new SerialPortStreamConnectionFactory(_ => openGate.Task);
        using var cts = new CancellationTokenSource();

        var connectTask = factory.ConnectAsync(cts.Token).AsTask();
        await Task.Yield();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(2)));

        openGate.SetResult(lateConnection);
        await disposedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Volatile.Read(ref lateConnection.DisposeCount).Should().Be(1);
    }

    private static INativeSerial CreateFakeNativeSerial(string portName, SerialBuffer buffer)
    {
        var native = Substitute.For<INativeSerial>();
        native.PortName.Returns(portName);
        native.BaudRate.Returns(9600);
        native.DataBits.Returns(8);
        native.Parity.Returns(Parity.None);
        native.StopBits.Returns(StopBits.One);
        native.Version.Returns("test-1.0");
        native.Buffer.Returns(buffer);
        native.IsOpen.Returns(false);
        native.IsRunning.Returns(false);
        return native;
    }

    private sealed class FakeCancelableConnectionContext(TaskCompletionSource<bool> disposedTcs) : IConnectionContext
    {
        public int DisposeCount;
        public string ConnectionId => "late";
        public string EndpointDescription => "late";
        public System.IO.Pipelines.PipeReader Input => throw new NotSupportedException();
        public System.IO.Pipelines.PipeWriter Output => throw new NotSupportedException();
        public CancellationToken ConnectionClosed => CancellationToken.None;
        public void Abort(string reason) { }
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref DisposeCount);
            disposedTcs.TrySetResult(true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeSerialStreamTarget(List<string> events) : SerialPortStreamConnectionFactory.ISerialPortStreamSessionTarget
    {
        public void Open() => events.Add("Open");
        public void DiscardInBuffer() => events.Add("DiscardIn");
        public void DiscardOutBuffer() => events.Add("DiscardOut");
        public IConnectionContext CreateContext(SerialPortStreamOptions options, Action onClosed)
            => new SerialPortStreamConnectionContext(new SerialPortStream(options.PortName), new MemoryStream(), ownsStream: true, options, onClosed);
        public void Release() { }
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
