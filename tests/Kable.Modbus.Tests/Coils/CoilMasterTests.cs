namespace Kable.Modbus.Tests.Coils;

using Common.Testing.Traits;
using Kable.Engine;
using Kable.Modbus.Messages;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class CoilMasterTests
{
    [Fact]
    public async Task ReadCoils_ValidReply_UnpacksLsbFirstAndTrimsPadding()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 2, 0x85, 0xFF }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        IModbusCoilMaster api = master;
        var result = await api.ReadCoilsAsync(10, 9);
        result.ShouldBe(new[] { true, false, true, false, false, false, false, true, true });
        session.Request!.FunctionCode.ShouldBe((byte)1);
        session.Request.Payload.ToArray().ShouldBe(new byte[] { 0, 10, 0, 9 });
    }

    [Fact]
    public async Task WriteCoils_ValidReply_PacksBitsAndValidatesEcho()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, r.Payload[..4]));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        await master.WriteMultipleCoilsAsync(20, new[] { true, false, true, false, false, false, false, true, true });
        session.Request!.FunctionCode.ShouldBe((byte)15);
        session.Request.Payload.ToArray().ShouldBe(new byte[] { 0, 20, 0, 9, 2, 0x85, 1 });
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 2001)]
    [InlineData(65535, 2)]
    public async Task ReadCoils_InvalidRange_ThrowsBeforeSending(ushort address, ushort count)
    {
        var session = new ReplySession(r => r);
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => master.ReadCoilsAsync(address, count));
        session.Request.ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1969)]
    public async Task WriteCoils_InvalidQuantity_ThrowsArgumentOutOfRange(int count)
    {
        var session = new ReplySession(r => r);
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => master.WriteMultipleCoilsAsync(0, new bool[count]));
        session.Request.ShouldBeNull();
    }

    [Theory]
    [InlineData(0)] // unit
    [InlineData(1)] // function
    [InlineData(2)] // protocol
    [InlineData(3)] // byte count
    public async Task ReadCoils_WrongResponse_ThrowsModbusException(int fault)
    {
        var session = new ReplySession(r => new(r.TransactionId,
            fault == 0 ? (byte)2 : r.UnitId, fault == 1 ? (byte)2 : r.FunctionCode,
            fault == 3 ? new byte[] { 2, 1 } : new byte[] { 1, 1 }, fault == 2 ? (ushort)1 : (ushort)0));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        await Should.ThrowAsync<ModbusException>(() => master.ReadCoilsAsync(0, 1));
    }

    [Fact]
    public async Task WriteCoils_WrongEcho_ThrowsModbusException()
    {
        await using var master = new ModbusTcpMaster(new ReplySession(r => new(r.TransactionId, r.UnitId,
            r.FunctionCode, new byte[] { 0, 1, 0, 1 })), new ModbusTcpOptions());
        await Should.ThrowAsync<ModbusException>(() => master.WriteMultipleCoilsAsync(0, new[] { true }));
    }

    [Fact]
    public async Task ReadCoils_DeviceException_PreservesExceptionCodeAndMessage()
    {
        await using var master = new ModbusTcpMaster(new ReplySession(r => new(r.TransactionId, r.UnitId,
            0x81, new byte[] { 2 })), new ModbusTcpOptions());
        var error = await Should.ThrowAsync<ModbusException>(() => master.ReadCoilsAsync(0, 1));
        error.ExceptionCode.ShouldBe((byte)2);
        error.Message.ShouldContain("Code 0x02");
    }

    [Fact]
    public void MessageFactories_BoundaryValues_AcceptLastAddressAndMaxQuantity()
    {
        ModbusTcpMessage.CreateReadCoils(1, 1, 65535, 1).Payload.Length.ShouldBe(4);
        ModbusTcpMessage.CreateWriteMultipleCoils(1, 1, 0, new bool[1968]).Payload.Length.ShouldBe(251);
    }
}

internal sealed class ReplySession(Func<ModbusTcpMessage, ModbusTcpMessage> reply) : IDeviceSession<ModbusTcpMessage>
{
    public ModbusTcpMessage? Request { get; private set; }
    public bool IsConnected => true;
    public CommHealthMetrics HealthMetrics => throw new NotSupportedException();
    public IAsyncEnumerable<ModbusTcpMessage> Stream => throw new NotSupportedException();
    public ValueTask<TResponse> RequestAsync<TResponse>(ModbusTcpMessage request, TimeSpan timeout, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Request = request;
        return new((TResponse)(object)reply(request));
    }
    public ValueTask StartAsync(CancellationToken ct = default) => default;
    public ValueTask StopAsync() => default;
    public ValueTask DisposeAsync() => default;
    public ValueTask SendAsync(ModbusTcpMessage message, CancellationToken ct = default) => throw new NotSupportedException();
    public ValueTask SendUrgentAsync(ModbusTcpMessage message) => throw new NotSupportedException();
}
