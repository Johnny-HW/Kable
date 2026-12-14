namespace Kable.Modbus.Tests.Data;

using Common.Testing.Traits;
using Kable.Modbus.Data;
using Kable.Modbus.Tests.Coils;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PlcTagClientTests
{
    [Fact]
    public async Task ReadAsync_ScaledSingleTag_ReadsAddressOrderScaleAndUnit()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 4, 0, 0, 0x41, 0x48 }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var tag = new PlcTag("temperature", 100, PlcValueKind.Single, PlcDataOrder.WordSwap, Scale: 2, Offset: -5, Unit: "C");
        var result = await new PlcTagClient(master).ReadAsync(tag);
        result.RawValue.ShouldBe(12.5f);
        result.Value.ShouldBe(20d);
        result.Tag.Unit.ShouldBe("C");
        session.Request!.Payload.ToArray().ShouldBe(new byte[] { 0, 100, 0, 2 });
    }

    [Fact]
    public async Task WriteAsync_ScaledUInt16_AppliesInverseAndRejectsFractional()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, r.Payload[..4]));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var client = new PlcTagClient(master);
        var tag = new PlcTag("speed", 10, PlcValueKind.UInt16, Scale: 0.1, Unit: "rpm");
        await client.WriteAsync(tag, 12.5);
        session.Request!.Payload.ToArray().ShouldBe(new byte[] { 0, 10, 0, 1, 2, 0, 125 });
        await Should.ThrowAsync<ArgumentException>(() => client.WriteAsync(tag, 12.55));
    }

    [Fact]
    public async Task ReadWriteAsync_AsciiAndInputRegister_EnforceContracts()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 4, 65, 66, 67, 0 }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var client = new PlcTagClient(master);
        var tag = new PlcTag("model", 0, PlcValueKind.Ascii, StringRegisters: 2, Area: PlcRegisterArea.Input);
        (await client.ReadAsync(tag)).Value.ShouldBe("ABC");
        session.Request!.FunctionCode.ShouldBe((byte)4);
        await Should.ThrowAsync<InvalidOperationException>(() => client.WriteAsync(tag, "X"));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => client.ReadAsync(tag with { Scale = 0 }));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => client.ReadAsync(tag with { Address = 65535 }));
    }
}
