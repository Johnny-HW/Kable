namespace Kable.Tests.Cases;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Tests.Fixtures;
using Shouldly;
using Xunit;

[Collection("HardwareTransportTests")]
[Trait(TestCategories.Category, TestCategories.Unit)]
public class WatchdogTimeoutAndDisconnectTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public async Task RequestAsync_HardwareSilence_ThrowsDeviceTimeoutExceptionAndReleasesLock(int timeoutMs)
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        Func<Task> actTimeout = async () => await session.RequestAsync<string>("SILENT_CMD", TimeSpan.FromMilliseconds(timeoutMs));

        var ex = await Should.ThrowAsync<DeviceTimeoutException>(actTimeout);
        ex.Command.ShouldBe("SILENT_CMD");

        // Fail-safe industrial design: FIFO timeout aborts the session
        session.IsConnected.ShouldBeFalse();

        // Next request on disconnected session must fail-fast with DeviceDisconnectedException
        Func<Task> actNext = async () => await session.RequestAsync<string>("NEXT_CMD", TimeSpan.FromSeconds(2));
        await Should.ThrowAsync<DeviceDisconnectedException>(actNext);
    }

    [Fact]
    public async Task RequestAsync_HardwareDisconnectedDuringWait_ThrowsDeviceDisconnectedExceptionFailFast()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        var pendingTask = session.RequestAsync<string>("WAITING_CMD", TimeSpan.FromSeconds(5)).AsTask();
        var read = await factory.Context.RemoteRead.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        factory.Context.RemoteRead.AdvanceTo(read.Buffer.End);

        factory.Context.Abort("Physical Cable Disconnected");

        Func<Task> act = async () => await pendingTask;
        await Should.ThrowAsync<DeviceDisconnectedException>(act);

        session.IsConnected.ShouldBeFalse();

        Func<Task> actNew = async () => await session.RequestAsync<string>("NEXT_NEW_CMD", TimeSpan.FromSeconds(1));
        await Should.ThrowAsync<DeviceDisconnectedException>(actNew);
    }
}
