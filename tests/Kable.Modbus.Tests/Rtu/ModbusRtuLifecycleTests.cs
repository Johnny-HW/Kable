namespace Kable.Modbus.Tests.Rtu;

using System.IO.Ports;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Modbus.Rtu;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusRtuLifecycleTests
{
    [Fact]
    public async Task ReadCoils_QueueTimeout_DoesNotCloseActiveExchange()
    {
        await using var link = await RtuTestLink.OpenAsync();
        var first = link.Master.ReadCoilsAsync(0, 1);
        await link.ReadRequestAsync();
        link.Master.DefaultTimeout = TimeSpan.FromMilliseconds(50);
        var queued = link.Master.ReadCoilsAsync(1, 1);
        await Should.ThrowAsync<DeviceTimeoutException>(() => queued);
        link.Master.IsConnected.ShouldBeTrue();
        await link.RespondAsync([1, 1, 1, 1]);
        (await first)[0].ShouldBeTrue();
    }

    [Fact]
    public async Task ReadCoils_CancelBeforeTransmission_PreservesSession()
    {
        await using var link = await RtuTestLink.OpenAsync();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var ex = await Record.ExceptionAsync(() => link.Master.ReadCoilsAsync(0, 1, ct: canceled.Token));
        ex.ShouldBeAssignableTo<OperationCanceledException>();
        link.Master.IsConnected.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)] // wrong unit
    [InlineData(1)] // wrong function
    [InlineData(2)] // wrong quantity
    [InlineData(3)] // wrong write acknowledgement
    public async Task SendRequest_MismatchedResponse_ClosesSession(int fault)
    {
        await using var link = await RtuTestLink.OpenAsync();
        Task pending = fault == 3 ? link.Master.WriteSingleRegisterAsync(0, 1) : link.Master.ReadCoilsAsync(0, 1);
        await link.ReadRequestAsync();
        byte[] body = fault switch
        {
            0 => [2, 1, 1, 1],
            1 => [1, 2, 1, 1],
            2 => [1, 1, 2, 1, 0],
            _ => [1, 6, 0, 0, 0, 2]
        };
        await link.RespondAsync(body);
        await Should.ThrowAsync<DeviceDisconnectedException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
        link.Master.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task DisposeAsync_ActiveAndQueuedRequests_CancelsAll()
    {
        await using var link = await RtuTestLink.OpenAsync();
        var first = link.Master.ReadCoilsAsync(0, 1);
        await link.ReadRequestAsync();
        var queued = link.Master.ReadCoilsAsync(1, 1);
        await link.Master.DisposeAsync();
        var activeError = await Record.ExceptionAsync(() => first.WaitAsync(TimeSpan.FromSeconds(3)));
        var queuedError = await Record.ExceptionAsync(() => queued.WaitAsync(TimeSpan.FromSeconds(3)));
        (activeError is OperationCanceledException or DeviceDisconnectedException)
            .ShouldBeTrue($"Unexpected activeError: {activeError}");
        (queuedError is OperationCanceledException or DeviceDisconnectedException)
            .ShouldBeTrue($"Unexpected queuedError: {queuedError}");
        first.IsCompleted.ShouldBeTrue();
        queued.IsCompleted.ShouldBeTrue();
        link.Master.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public void Constructor_InvalidSerialOptions_ThrowsWithoutOpeningPort()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new ModbusRtuMaster(new ModbusRtuOptions { BaudRate = 0 }));
        Should.Throw<ArgumentOutOfRangeException>(() => new ModbusRtuMaster(new ModbusRtuOptions { DataBits = 7 }));
        Should.Throw<ArgumentOutOfRangeException>(() => new ModbusRtuMaster(new ModbusRtuOptions { DefaultUnitId = 0 }));
        Should.Throw<ArgumentOutOfRangeException>(() => new ModbusRtuMaster(new ModbusRtuOptions { Timeout = TimeSpan.Zero }));
        var defaultEightNOne = new ModbusRtuMaster(new ModbusRtuOptions { Parity = Parity.None, StopBits = StopBits.One });
        defaultEightNOne.IsConnected.ShouldBeFalse();
        Should.Throw<ArgumentException>(() => new ModbusRtuMaster(
            new ModbusRtuOptions { Parity = Parity.None, StopBits = StopBits.One, StrictSerialFraming = true }));
        Should.Throw<ArgumentOutOfRangeException>(() => new ModbusRtuMaster(new ModbusRtuOptions { ReconnectCooldown = TimeSpan.FromMilliseconds(-1) }));
        Should.Throw<ArgumentException>(() => new ModbusRtuMaster(new ModbusRtuOptions { StopBits = StopBits.None }));
        Should.Throw<ArgumentOutOfRangeException>(() => new ModbusRtuMaster(new ModbusRtuOptions { InterFrameDelay = TimeSpan.FromMilliseconds(-1) }));
    }

    [Fact]
    public async Task ConnectAndDisconnect_Lifecycle_UpdateIsConnected()
    {
        var (client, _) = Kable.Transports.InMemoryConnectionContext.CreatePair();
        await using var master = new ModbusRtuMaster(new SingleConnectionFactory(client), new ModbusRtuOptions());
        master.IsConnected.ShouldBeFalse();

        await master.ConnectAsync();
        master.IsConnected.ShouldBeTrue();

        await master.DisconnectAsync();
        master.IsConnected.ShouldBeFalse();
    }

    private sealed class SingleConnectionFactory(Kable.Core.IConnectionContext context) : Kable.Core.IConnectionFactory
    {
        public ValueTask<Kable.Core.IConnectionContext> ConnectAsync(CancellationToken ct = default)
            => ValueTask.FromResult(context);
    }
}
