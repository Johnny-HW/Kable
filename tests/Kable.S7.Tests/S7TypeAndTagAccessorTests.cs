namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core.Plc;
using Kable.S7.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class S7TypeAndTagAccessorTests
{
    [Fact]
    public void S7TypeConverter_S7StringAndWString_RoundTripCorrectly()
    {
        byte[] s7Buf = new byte[2 + 12];
        S7TypeConverter.EncodeS7String("HELLO-S7", 12, s7Buf);
        s7Buf[0].ShouldBe((byte)12);
        s7Buf[1].ShouldBe((byte)8);
        S7TypeConverter.DecodeS7String(s7Buf).ShouldBe("HELLO-S7");

        byte[] wBuf = new byte[4 + (10 * 2)];
        S7TypeConverter.EncodeWString("온도_℃12", 10, wBuf);
        BinaryPrimitives.ReadUInt16BigEndian(wBuf.AsSpan(0, 2)).ShouldBe((ushort)10);
        BinaryPrimitives.ReadUInt16BigEndian(wBuf.AsSpan(2, 2)).ShouldBe((ushort)6);
        S7TypeConverter.DecodeWString(wBuf).ShouldBe("온도_℃12");
    }

    [Fact]
    public void S7TypeConverter_DateAndTime_RoundTripsBcdLayout()
    {
        var dt1 = new DateTime(1995, 12, 31, 23, 59, 58, 987);
        byte[] raw1 = new byte[8];
        S7TypeConverter.EncodeDateAndTime(dt1, raw1);
        raw1[0].ShouldBe((byte)0x95);
        raw1[1].ShouldBe((byte)0x12);
        raw1[2].ShouldBe((byte)0x31);
        raw1[6].ShouldBe((byte)0x98);
        raw1[7].ShouldBe((byte)((7 << 4) | ((int)dt1.DayOfWeek + 1)));
        S7TypeConverter.DecodeDateAndTime(raw1).ShouldBe(dt1);

        var dt2 = new DateTime(2026, 6, 15, 8, 5, 3, 4);
        byte[] raw2 = new byte[8];
        S7TypeConverter.EncodeDateAndTime(dt2, raw2);
        raw2[0].ShouldBe((byte)0x26);
        S7TypeConverter.DecodeDateAndTime(raw2).ShouldBe(dt2);

        Should.Throw<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeDateAndTime(new DateTime(1989, 12, 31), raw1));
        Should.Throw<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeDateAndTime(new DateTime(2090, 1, 1), raw1));
        raw1[1] = 0xFA;
        Should.Throw<FormatException>(() => S7TypeConverter.DecodeDateAndTime(raw1));
    }

    [Fact]
    public void S7TypeConverter_S5Time_RoundTripsAllTimeBases()
    {
        TimeSpan[] samples =
        [
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromMilliseconds(1500),
            TimeSpan.FromSeconds(123),
            TimeSpan.FromSeconds(4500),
            TimeSpan.FromSeconds(9990)
        ];

        byte[] buf = new byte[2];
        foreach (var sample in samples)
        {
            S7TypeConverter.EncodeS5Time(sample, buf);
            S7TypeConverter.DecodeS5Time(buf).ShouldBe(sample);
        }

        Should.Throw<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeS5Time(TimeSpan.FromMilliseconds(-10), buf));
        Should.Throw<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeS5Time(TimeSpan.FromSeconds(9991), buf));
        Should.Throw<FormatException>(() => S7TypeConverter.DecodeS5Time([0x0A, 0x00]));
    }

    [Fact]
    public async Task ClientTypedMethods_AndStructCodec_RoundTripOverServer()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(S7Options.ForCpu(S7CpuType.S7_1500, "127.0.0.1", port: server.Port));
        await client.ConnectAsync();

        await client.WriteS7StringAsync("DB1.DBB0", "MOTOR_A", maxLength: 16);
        (await client.ReadS7StringAsync("DB1.DBB0", maxLength: 16)).ShouldBe("MOTOR_A");

        await client.WriteWStringAsync("DB1.DBB20", "라인#1", maxLength: 10);
        (await client.ReadWStringAsync("DB1.DBB20", maxLength: 10)).ShouldBe("라인#1");

        var timestamp = new DateTime(2026, 7, 19, 14, 22, 33, 456);
        await client.WriteDateAndTimeAsync("DB1.DBB50", timestamp);
        (await client.ReadDateAndTimeAsync("DB1.DBB50")).ShouldBe(timestamp);

        var timer = TimeSpan.FromSeconds(42);
        await client.WriteS5TimeAsync("DB1.DBW60", timer);
        (await client.ReadS5TimeAsync("DB1.DBW60")).ShouldBe(timer);

        var codec = new SampleMotorCodec();
        var written = new SampleMotor(Running: true, Speed: 1450, Torque: 12.5f);
        await client.WriteStructAsync(codec, written);
        SampleMotor readBack = await client.ReadStructAsync(codec);
        readBack.ShouldBe(written);
    }

    [Fact]
    public async Task S7PlcTagAccessor_ValidAndFailureCases_SupportsTypedReadWrite()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(S7Options.ForCpu(S7CpuType.S7_1500, "127.0.0.1", port: server.Port));
        IPlcTagAccessor accessor = new S7PlcTagAccessor(client);

        PlcReadResult<short> disconnected = await accessor.TryReadAsync<short>("DB1.DBW0");
        disconnected.IsSuccess.ShouldBeFalse();
        disconnected.ErrorCode.ShouldBe("DeviceDisconnected");

        await client.ConnectAsync();

        (await accessor.TryWriteAsync("DB1.DBX0.2", true)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<bool>("DB1.DBX0.2")).Value.ShouldBeTrue();

        (await accessor.TryWriteAsync("DB1.DBB2", (byte)0x7F)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<byte>("DB1.DBB2")).Value.ShouldBe((byte)0x7F);

        (await accessor.TryWriteAsync("DB1.DBW4", (ushort)54321)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<ushort>("DB1.DBW4")).Value.ShouldBe((ushort)54321);

        (await accessor.TryWriteAsync("DB1.DBD6", 987654321u)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<uint>("DB1.DBD6")).Value.ShouldBe(987654321u);

        (await accessor.TryWriteAsync("DB1.DBD10", 3.1415926535)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<double>("DB1.DBD10")).Value.ShouldBe(3.1415926535);

        PlcReadResult<byte[]> raw = await accessor.TryReadBytesAsync("DB1.DBW4", 2);
        raw.IsSuccess.ShouldBeTrue();
        BinaryPrimitives.ReadUInt16BigEndian(raw.Value).ShouldBe((ushort)54321);

        PlcReadResult<int> badAddr = await accessor.TryReadAsync<int>("INVALID_TAG");
        badAddr.IsSuccess.ShouldBeFalse();
        badAddr.ErrorCode.ShouldBe("INVALID_ADDRESS");

        PlcReadResult<Guid> unsupported = await accessor.TryReadAsync<Guid>("DB1.DBB0");
        unsupported.IsSuccess.ShouldBeFalse();
        unsupported.ErrorCode.ShouldBe("UNSUPPORTED_TYPE");

        server.InjectReturnCode(S7Area.DataBlock, 77, S7ReturnCode.ObjectDoesNotExist);
        PlcReadResult<short> plcErr = await accessor.TryReadAsync<short>("DB77.DBW0");
        plcErr.IsSuccess.ShouldBeFalse();
        plcErr.ErrorCode.ShouldBe("HardwareFault");
    }

    private readonly record struct SampleMotor(bool Running, short Speed, float Torque);

    private sealed class SampleMotorCodec : IS7StructCodec<SampleMotor>
    {
        public ushort DbNumber => 12;
        public int ByteLength => 8;

        public SampleMotor ReadFrom(ReadOnlySpan<byte> source)
        {
            bool running = (source[0] & 0x01) != 0;
            short speed = BinaryPrimitives.ReadInt16BigEndian(source.Slice(2, 2));
            float torque = BinaryPrimitives.ReadSingleBigEndian(source.Slice(4, 4));
            return new SampleMotor(running, speed, torque);
        }

        public void WriteTo(SampleMotor value, Span<byte> destination)
        {
            destination.Slice(0, ByteLength).Clear();
            if (value.Running) destination[0] |= 0x01;
            BinaryPrimitives.WriteInt16BigEndian(destination.Slice(2, 2), value.Speed);
            BinaryPrimitives.WriteSingleBigEndian(destination.Slice(4, 4), value.Torque);
        }
    }
}
