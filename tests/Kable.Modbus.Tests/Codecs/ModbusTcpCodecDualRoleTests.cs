namespace Kable.Modbus.Tests.Codecs;

using System.Buffers;
using System.Buffers.Binary;
using Common.Testing.Traits;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Shouldly;
using Xunit;

/// <summary>
/// MBAP Length already covers both request and response. These tests lock that
/// dual-role behavior so a SimPort slave can reuse ModbusTcpCodec unchanged.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusTcpCodecDualRoleTests
{
    [Fact]
    public void EncodeThenTryDecode_Fc03Request_PreservesAddressAndQuantity()
    {
        var codec = new ModbusTcpCodec();
        var writer = new ArrayBufferWriter<byte>();
        var request = ModbusTcpMessage.CreateReadRegisters(0x0010, 0x01, 0x03, startAddress: 100, quantity: 2);

        codec.Encode(request, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var parsed).ShouldBeTrue();
        parsed.ShouldNotBeNull();
        seq.Length.ShouldBe(0);
        parsed.TransactionId.ShouldBe((ushort)0x0010);
        parsed.FunctionCode.ShouldBe((byte)0x03);
        parsed.Payload.Length.ShouldBe(4);
        BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(0, 2)).ShouldBe((ushort)100);
        BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(2, 2)).ShouldBe((ushort)2);
    }

    [Fact]
    public void EncodeThenTryDecode_Fc03Response_PreservesByteCountAndRegisters()
    {
        var codec = new ModbusTcpCodec();
        var writer = new ArrayBufferWriter<byte>();
        byte[] payload = new byte[5];
        payload[0] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(1, 2), 0x1234);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(3, 2), 0x5678);
        var response = new ModbusTcpMessage(0x0010, 0x01, 0x03, payload);

        codec.Encode(response, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var parsed).ShouldBeTrue();
        parsed.ShouldNotBeNull();
        seq.Length.ShouldBe(0);
        parsed.FunctionCode.ShouldBe((byte)0x03);
        parsed.Payload.Length.ShouldBe(5);
        parsed.Payload.Span[0].ShouldBe((byte)4);
        BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(1, 2)).ShouldBe((ushort)0x1234);
        BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(3, 2)).ShouldBe((ushort)0x5678);
    }

    [Fact]
    public void EncodeThenTryDecode_Fc16Request_PreservesWritePdu()
    {
        var codec = new ModbusTcpCodec();
        var writer = new ArrayBufferWriter<byte>();
        ushort[] values = [0xAAAA, 0xBBBB];
        var request = ModbusTcpMessage.CreateWriteMultipleRegisters(0x0020, 0x01, 200, values);

        codec.Encode(request, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var parsed).ShouldBeTrue();
        parsed.ShouldNotBeNull();
        parsed.FunctionCode.ShouldBe((byte)0x10);
        parsed.Payload.Length.ShouldBe(9);
        BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(0, 2)).ShouldBe((ushort)200);
        BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(2, 2)).ShouldBe((ushort)2);
        parsed.Payload.Span[4].ShouldBe((byte)4);
    }

    [Fact]
    public void TryExtractCorrelationKey_ValidMessage_ReturnsTransactionIdAndExtractsCorrelationId()
    {
        var codec = new ModbusTcpCodec();
        var msg = new ModbusTcpMessage(0x1234, 0x01, 0x03, ReadOnlyMemory<byte>.Empty);

        codec.ShouldBeAssignableTo<Kable.Codecs.INumericCorrelationCodec<ModbusTcpMessage>>();
        codec.TryExtractCorrelationKey(msg, out ulong key).ShouldBeTrue();
        key.ShouldBe(0x1234UL);
        codec.ExtractCorrelationId(msg).ShouldBe("4660");
    }
}
