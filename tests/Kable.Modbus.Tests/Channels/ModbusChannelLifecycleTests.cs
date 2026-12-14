namespace Kable.Tests.Channels;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.Channels;
using Kable.Core;
using Kable.Core.Checksums;
using Kable.Exceptions;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusChannelLifecycleTests
{
    private static readonly byte[] Request = [1, 5, 0, 1, 255, 0];

    [Fact]
    public async Task OpenAsync_AfterFailedConnection_CreatesFreshConnection()
    {
        var factory = new FreshFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        var old = factory.Last!;
        await Should.ThrowAsync<DeviceTimeoutException>(() => channel.SendAndReceiveFrameAsync(
            Request, TimeSpan.FromMilliseconds(100)).AsTask());
        await channel.OpenAsync();
        factory.Last.ShouldNotBeSameAs(old);
        old.DisposeCount.ShouldBe(1);
        var pending = channel.SendAndReceiveFrameAsync(Request, TimeSpan.FromSeconds(5)).AsTask();
        var sent = await factory.Last!.TestOutputReader.ReadAsync();
        factory.Last.TestOutputReader.AdvanceTo(sent.Buffer.End);
        byte[] response = new byte[8];
        Crc16Modbus.Append(Request, response);
        await factory.Last.TestInputWriter.WriteAsync(response);
        (await pending).ShouldBe(response);
        channel.IsOpen.ShouldBeTrue();
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_CleanupFailure_DoesNotReplaceRequestTimeout()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        factory.Context.FailCleanup = true;
        await Should.ThrowAsync<DeviceTimeoutException>(() => channel.SendAndReceiveFrameAsync(
            Request, TimeSpan.FromMilliseconds(100)).AsTask());
        channel.IsOpen.ShouldBeFalse();
        factory.Context.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public async Task DisposeDuringConnect_CancelsConnection_AndIsShared()
    {
        var factory = new DelayedFactory();
        var channel = new KableModbusDeviceChannel(factory);
        var opening = channel.OpenAsync();
        await factory.Entered.WaitAsync(TimeSpan.FromSeconds(5));
        var first = channel.DisposeAsync().AsTask();
        var second = channel.DisposeAsync().AsTask();
        var openEx = await Record.ExceptionAsync(() => opening);
        openEx.ShouldBeAssignableTo<OperationCanceledException>();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        channel.IsOpen.ShouldBeFalse();
        await Should.ThrowAsync<ObjectDisposedException>(() => channel.OpenAsync());
    }

    [Fact]
    public async Task OpenAsync_ConcurrentCalls_ShareOneConnectionAttempt()
    {
        var factory = new ControlledFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        var first = channel.OpenAsync();
        await factory.Entered.WaitAsync(TimeSpan.FromSeconds(5));
        var second = channel.OpenAsync();
        second.IsCompleted.ShouldBeFalse();
        factory.Release.Set();
        await Task.WhenAll(first, second);
        factory.ConnectCount.ShouldBe(1);
    }

    [Fact]
    public async Task DisposeAsync_ConcurrentCloseAndDispose_DisposeConnectionOnce()
    {
        var factory = new MockTestConnectionFactory();
        var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        await Task.WhenAll(channel.CloseAsync(), channel.DisposeAsync().AsTask(), channel.DisposeAsync().AsTask());
        factory.Context.DisposeCount.ShouldBe(1);
    }

    private sealed class FreshFactory : IConnectionFactory
    {
        public MockTestConnectionContext? Last { get; private set; }
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Last = new MockTestConnectionContext();
            return new ValueTask<IConnectionContext>(Last);
        }
    }

    private sealed class DelayedFactory : IConnectionFactory
    {
        private readonly AsyncTestSignal _neverSet = new();
        public AsyncTestSignal Entered { get; } = new();
        public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
        {
            Entered.Set();
            await _neverSet.WaitAsync(ct);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class ControlledFactory : IConnectionFactory
    {
        public int ConnectCount { get; private set; }
        public AsyncTestSignal Entered { get; } = new();
        public AsyncTestSignal Release { get; } = new();
        public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
        {
            ConnectCount++;
            Entered.Set();
            await Release.WaitAsync(ct);
            return new MockTestConnectionContext();
        }
    }
}
