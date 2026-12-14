namespace Kable.Tests.Channels;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Channels;
using Kable.Exceptions;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusChannelFailureTests
{
    private static readonly byte[] Request = [1, 5, 0, 1, 255, 0];

    [Fact]
    public async Task SendAndReceiveFrameAsync_TimeoutAfterSend_ClosesConnection()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        var ex = await Should.ThrowAsync<DeviceTimeoutException>(() =>
            channel.SendAndReceiveFrameAsync(Request, TimeSpan.FromMilliseconds(50)).AsTask());
        ex.Command.ShouldBe("Modbus:ModbusDevice");
        ((IKableError)ex).ErrorCode.ShouldBe(Kable.Localization.KableErrorCode.DeviceTimeout);
        channel.IsOpen.ShouldBeFalse();
        factory.Context.IsDisposed.ShouldBeTrue();
        await Should.ThrowAsync<InvalidOperationException>(() =>
            channel.SendAndReceiveFrameAsync(Request, TimeSpan.FromSeconds(1)).AsTask());
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_CancellationAfterSend_ClosesConnection()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        using var cts = new CancellationTokenSource();
        var pending = channel.SendAndReceiveFrameAsync(Request, Timeout.InfiniteTimeSpan, cts.Token).AsTask();
        var sent = await factory.Context.TestOutputReader.ReadAsync();
        factory.Context.TestOutputReader.AdvanceTo(sent.Buffer.End);
        cts.Cancel();
        var ex = await Record.ExceptionAsync(() => pending);
        ex.ShouldBeAssignableTo<OperationCanceledException>();
        channel.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_CancellationAndInvalidTimeoutBeforeSend_PreserveConnection()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        var cancelEx = await Record.ExceptionAsync(() => channel.SendAndReceiveFrameAsync(
            Request, TimeSpan.FromSeconds(1), new CancellationToken(true)).AsTask());
        cancelEx.ShouldBeAssignableTo<OperationCanceledException>();
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => channel.SendAndReceiveFrameAsync(
            Request, TimeSpan.FromMilliseconds(-2)).AsTask());
        channel.IsOpen.ShouldBeTrue();
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_LockWaitTimeout_PreservesActiveRequest()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        using var cts = new CancellationTokenSource();
        var first = channel.SendAndReceiveFrameAsync(Request, Timeout.InfiniteTimeSpan, cts.Token).AsTask();
        var sent = await factory.Context.TestOutputReader.ReadAsync();
        factory.Context.TestOutputReader.AdvanceTo(sent.Buffer.End);
        try
        {
            var waiting = channel.SendAndReceiveFrameAsync(Request, TimeSpan.FromMilliseconds(50)).AsTask();
            await Should.ThrowAsync<DeviceTimeoutException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(2)));
            waiting.IsCompleted.ShouldBeTrue();
            channel.IsOpen.ShouldBeTrue();
        }
        finally { cts.Cancel(); }
        var firstEx = await Record.ExceptionAsync(() => first);
        firstEx.ShouldBeAssignableTo<OperationCanceledException>();
    }

    [Fact]
    public async Task Close_CancelsActiveRequest_AndDisposeIsTerminal()
    {
        var factory = new MockTestConnectionFactory();
        var channel = new KableModbusDeviceChannel(factory);
        await Task.WhenAll(channel.OpenAsync(), channel.OpenAsync());
        factory.ConnectCount.ShouldBe(1);
        var pending = channel.SendAndReceiveFrameAsync(Request, Timeout.InfiniteTimeSpan).AsTask();
        var sent = await factory.Context.TestOutputReader.ReadAsync();
        factory.Context.TestOutputReader.AdvanceTo(sent.Buffer.End);
        await channel.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Should.ThrowAsync<DeviceDisconnectedException>(() => pending);
        await Task.WhenAll(channel.DisposeAsync().AsTask(), channel.DisposeAsync().AsTask());
        await Should.ThrowAsync<ObjectDisposedException>(() => channel.OpenAsync());
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_InputCompletion_IsPhysicalDisconnect()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory);
        await channel.OpenAsync();
        var pending = channel.SendAndReceiveFrameAsync(Request, Timeout.InfiniteTimeSpan).AsTask();
        var sent = await factory.Context.TestOutputReader.ReadAsync();
        factory.Context.TestOutputReader.AdvanceTo(sent.Buffer.End);
        await factory.Context.TestInputWriter.CompleteAsync();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => pending);
        channel.IsOpen.ShouldBeFalse();
    }
}
