namespace Kable.Modbus.Tests.Rtu;

using System.Diagnostics;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Modbus.Rtu;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class ModbusRtuMasterTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(15)]
    [InlineData(16)]
    public async Task SupportedOperations_AllFunctions_SendRtuFramesAndParseReplies(int function)
    {
        await using var link = await RtuTestLink.OpenAsync();
        var master = link.Master;
        var pending = function switch
        {
            1 => VerifyBits(master.ReadCoilsAsync(0, 9)),
            2 => VerifyBits(master.ReadDiscreteInputsAsync(0, 9)),
            3 => VerifyWords(master.ReadHoldingRegistersAsync(0, 2)),
            4 => VerifyWords(master.ReadInputRegistersAsync(0, 2)),
            5 => master.WriteSingleCoilAsync(0, true),
            6 => master.WriteSingleRegisterAsync(0, 0x1234),
            15 => master.WriteMultipleCoilsAsync(0, new[] { true, false, true }),
            _ => master.WriteMultipleRegistersAsync(0, new ushort[] { 0x1234, 0x5678 })
        };
        var request = await link.ReadRequestAsync();
        request[1].ShouldBe((byte)function);
        request[0].ShouldBe((byte)1);
        if (function is 1 or 2) await link.RespondAsync([1, (byte)function, 2, 0x85, 1], fragmented: true);
        else if (function is 3 or 4) await link.RespondAsync([1, (byte)function, 4, 0x12, 0x34, 0x56, 0x78]);
        else await link.RespondAsync(request[..6]);
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task ReadHoldingRegisters_DeviceException_PreservesHealthySession()
    {
        await using var link = await RtuTestLink.OpenAsync();
        var pending = link.Master.ReadHoldingRegistersAsync(0, 1);
        await link.ReadRequestAsync();
        await link.RespondAsync([1, 0x83, 2]);
        var error = await Should.ThrowAsync<ModbusException>(() => pending);
        error.ExceptionCode.ShouldBe((byte)2);
        error.Message.ShouldContain("Code 0x02");
        link.Master.IsConnected.ShouldBeTrue();
        var next = link.Master.ReadHoldingRegistersAsync(0, 1);
        await link.ReadRequestAsync();
        await link.RespondAsync([1, 3, 2, 0, 7]);
        (await next).ShouldBe(new ushort[] { 7 });
    }

    [Fact]
    public async Task ReadHoldingRegisters_ConcurrentRequests_SerializeWithFrameDelay()
    {
        await using var link = await RtuTestLink.OpenAsync(new ModbusRtuOptions { InterFrameDelay = TimeSpan.FromMilliseconds(50) });
        var first = link.Master.ReadHoldingRegistersAsync(0, 1);
        var second = link.Master.ReadHoldingRegistersAsync(1, 1);
        await link.ReadRequestAsync();
        second.IsCompleted.ShouldBeFalse();
        long sent = Stopwatch.GetTimestamp();
        await link.RespondAsync([1, 3, 2, 0, 1]);
        await link.ReadRequestAsync();
        Stopwatch.GetElapsedTime(sent).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(45));
        await link.RespondAsync([1, 3, 2, 0, 2]);
        (await first).ShouldBe(new ushort[] { 1 });
        (await second).ShouldBe(new ushort[] { 2 });
    }

    [Fact]
    public async Task ReadCoils_TimeoutAfterSend_ClosesSessionAndRejectsReuse()
    {
        await using var link = await RtuTestLink.OpenAsync(new ModbusRtuOptions { Timeout = TimeSpan.FromMilliseconds(100) });
        var pending = link.Master.ReadCoilsAsync(0, 1);
        await link.ReadRequestAsync();
        await Should.ThrowAsync<DeviceTimeoutException>(() => pending);
        link.Master.IsConnected.ShouldBeFalse();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => link.Master.ReadCoilsAsync(0, 1));
    }

    [Fact]
    public async Task ReadCoils_CancelAfterSend_ClosesSession()
    {
        await using var link = await RtuTestLink.OpenAsync();
        using var cancel = new CancellationTokenSource();
        var pending = link.Master.ReadCoilsAsync(0, 1, ct: cancel.Token);
        await link.ReadRequestAsync();
        cancel.Cancel();
        var ex = await Record.ExceptionAsync(() => pending);
        ex.ShouldBeAssignableTo<OperationCanceledException>();
        link.Master.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task ReadCoils_CancelWhileQueued_PreservesSession()
    {
        await using var link = await RtuTestLink.OpenAsync();
        var first = link.Master.ReadCoilsAsync(0, 1);
        await link.ReadRequestAsync();
        using var cancel = new CancellationTokenSource();
        var second = link.Master.ReadCoilsAsync(1, 1, ct: cancel.Token);
        cancel.Cancel();
        var ex = await Record.ExceptionAsync(() => second);
        ex.ShouldBeAssignableTo<OperationCanceledException>();
        await link.RespondAsync([1, 1, 1, 1]);
        (await first)[0].ShouldBeTrue();
        link.Master.IsConnected.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(248)]
    public async Task ReadCoils_InvalidUnitId_ThrowsBeforeSend(byte unit)
    {
        await using var link = await RtuTestLink.OpenAsync();
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => link.Master.ReadCoilsAsync(0, 1, unit));
        link.Master.IsConnected.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadCoils_CrcFailureOrDisconnect_ThrowsDeviceDisconnected(bool corrupt)
    {
        await using var link = await RtuTestLink.OpenAsync();
        var pending = link.Master.ReadCoilsAsync(0, 1);
        await link.ReadRequestAsync();
        if (corrupt) await link.RespondAsync([1, 1, 1, 1], corrupt: true);
        else await link.DisconnectAsync();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
        link.Master.IsConnected.ShouldBeFalse();
    }

    private static async Task VerifyBits(Task<bool[]> operation) =>
        (await operation).ShouldBe(new[] { true, false, true, false, false, false, false, true, true });
    private static async Task VerifyWords(Task<ushort[]> operation) =>
        (await operation).ShouldBe(new ushort[] { 0x1234, 0x5678 });
}
