namespace Kable.Modbus.Tests.Codecs;

using System.Buffers;
using Common.Testing.Traits;
using Kable.Core.Checksums;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusRtuMasterCodecTests
{
    [Fact]
    public void Encode_ReadRequest_UsesKnownCrcAndOmitsMbap()
    {
        var output = new ArrayBufferWriter<byte>();
        new ModbusRtuMasterCodec().Encode(ModbusTcpMessage.CreateReadRegisters(123, 1, 3, 0, 10), output);
        output.WrittenSpan.ToArray().ShouldBe(new byte[] { 1, 3, 0, 0, 0, 10, 0xC5, 0xCD });
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    public void TryDecode_FragmentedResponses_ConsumeOnlyWhenComplete(byte function, byte count)
    {
        byte[] body = new byte[3 + count];
        body[0] = 1;
        body[1] = function;
        body[2] = count;
        byte[] frame = Frame(body);
        var codec = new ModbusRtuMasterCodec();
        for (int i = 0; i < frame.Length; i++)
        {
            var partial = new ReadOnlySequence<byte>(frame.AsMemory(0, i));
            codec.TryDecode(ref partial, out _).ShouldBeFalse();
            partial.Length.ShouldBe(i);
        }
        var input = new ReadOnlySequence<byte>(frame);
        codec.TryDecode(ref input, out var result).ShouldBeTrue();
        result.ShouldNotBeNull();
        result.FunctionCode.ShouldBe(function);
        result.Payload.ToArray().ShouldBe(body.AsSpan(2).ToArray());
        input.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void TryDecode_TwoFramesAndSegmentedInput_DecodesBoth()
    {
        byte[] frame = Frame([1, 3, 2, 0x12, 0x34]);
        var first = new Segment(frame.AsMemory(0, 2));
        var last = first.Append(frame.AsMemory(2));
        var segmented = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        var codec = new ModbusRtuMasterCodec();
        codec.TryDecode(ref segmented, out var result).ShouldBeTrue();
        result.ShouldNotBeNull();
        result.Payload.ToArray().ShouldBe(new byte[] { 2, 0x12, 0x34 });
        var joined = new ReadOnlySequence<byte>(frame.Concat(frame).ToArray());
        codec.TryDecode(ref joined, out _).ShouldBeTrue();
        joined.Length.ShouldBe(frame.Length);
        codec.TryDecode(ref joined, out _).ShouldBeTrue();
        joined.IsEmpty.ShouldBeTrue();
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(15)]
    [InlineData(16)]
    public void TryDecode_WriteAcknowledgement_DecodesFourBytePayload(byte function)
    {
        var input = new ReadOnlySequence<byte>(Frame([1, function, 0, 1, 0, 2]));
        new ModbusRtuMasterCodec().TryDecode(ref input, out var response).ShouldBeTrue();
        response.ShouldNotBeNull();
        response.Payload.Length.ShouldBe(4);
    }

    [Fact]
    public void TryDecode_ExceptionResponse_SetsExceptionCode()
    {
        var input = new ReadOnlySequence<byte>(Frame([1, 0x83, 2]));
        new ModbusRtuMasterCodec().TryDecode(ref input, out var response).ShouldBeTrue();
        response.ShouldNotBeNull();
        response.IsException.ShouldBeTrue();
        response.ExceptionCode.ShouldBe((byte)2);
    }

    [Fact]
    public void TryDecode_BadCrcAndInvalidHeader_FailClosed()
    {
        byte[] corrupt = Frame([1, 3, 2, 0, 1]);
        corrupt[^1] ^= 0xFF;
        Should.Throw<InvalidDataException>(() => Decode(corrupt));
        Should.Throw<InvalidDataException>(() => Decode([1, 3, 255]));
        Should.Throw<InvalidDataException>(() => Decode([1, 0x7F, 0]));
        Should.Throw<InvalidDataException>(() => Decode([0, 3, 2]));
    }

    [Fact]
    public void TryDecode_WrongUnitOrFunction_ThrowsInvalidDataException()
    {
        var codec = new ModbusRtuMasterCodec();
        codec.Encode(ModbusTcpMessage.CreateReadCoils(1, 1, 0, 1), new ArrayBufferWriter<byte>());
        Should.Throw<InvalidDataException>(() => DecodeWith(codec, Frame([2, 1, 1, 0])));
        Should.Throw<InvalidDataException>(() => DecodeWith(codec, Frame([1, 2, 1, 0])));
    }

    private static void Decode(byte[] frame) => DecodeWith(new ModbusRtuMasterCodec(), frame);
    private static void DecodeWith(ModbusRtuMasterCodec codec, byte[] frame)
    {
        var input = new ReadOnlySequence<byte>(frame);
        codec.TryDecode(ref input, out _);
    }
    private static byte[] Frame(byte[] body)
    {
        byte[] frame = new byte[body.Length + 2];
        Crc16Modbus.Append(body, frame);
        return frame;
    }
    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
