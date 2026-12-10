namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.S7.Protocol;
using Xunit;

public sealed class S7TypeAndTagAccessorTests
{
    [Fact]
    public void S7TypeConverter_S7StringAndWString_RoundTripCorrectly()
    {
        byte[] s7Buf = new byte[2 + 12];
        S7TypeConverter.EncodeS7String("HELLO-S7", 12, s7Buf);
        Assert.Equal((byte)12, s7Buf[0]);
        Assert.Equal((byte)8, s7Buf[1]);
        Assert.Equal("HELLO-S7", S7TypeConverter.DecodeS7String(s7Buf));

        byte[] wBuf = new byte[4 + (10 * 2)];
        S7TypeConverter.EncodeWString("온도_℃12", 10, wBuf);
        Assert.Equal((ushort)10, BinaryPrimitives.ReadUInt16BigEndian(wBuf.AsSpan(0, 2)));
        Assert.Equal((ushort)6, BinaryPrimitives.ReadUInt16BigEndian(wBuf.AsSpan(2, 2)));
        Assert.Equal("온도_℃12", S7TypeConverter.DecodeWString(wBuf));
    }

    [Fact]
    public void S7TypeConverter_DateAndTime_RoundTripsBcdLayout()
    {
        var dt1 = new DateTime(1995, 12, 31, 23, 59, 58, 987);
        byte[] raw1 = new byte[8];
        S7TypeConverter.EncodeDateAndTime(dt1, raw1);
        Assert.Equal((byte)0x95, raw1[0]);
        Assert.Equal((byte)0x12, raw1[1]);
        Assert.Equal((byte)0x31, raw1[2]);
        Assert.Equal((byte)0x98, raw1[6]);
        Assert.Equal((byte)((7 << 4) | ((int)dt1.DayOfWeek + 1)), raw1[7]);
        Assert.Equal(dt1, S7TypeConverter.DecodeDateAndTime(raw1));

        var dt2 = new DateTime(2026, 6, 15, 8, 5, 3, 4);
        byte[] raw2 = new byte[8];
        S7TypeConverter.EncodeDateAndTime(dt2, raw2);
        Assert.Equal((byte)0x26, raw2[0]);
        Assert.Equal(dt2, S7TypeConverter.DecodeDateAndTime(raw2));

        Assert.Throws<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeDateAndTime(new DateTime(1989, 12, 31), raw1));
        Assert.Throws<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeDateAndTime(new DateTime(2090, 1, 1), raw1));
        raw1[1] = 0xFA;
        Assert.Throws<FormatException>(() => S7TypeConverter.DecodeDateAndTime(raw1));
    }

    [Fact]
    public void S7TypeConverter_S5Time_AllTimeBasesRoundTrip()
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
            Assert.Equal(sample, S7TypeConverter.DecodeS5Time(buf));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeS5Time(TimeSpan.FromMilliseconds(-10), buf));
        Assert.Throws<ArgumentOutOfRangeException>(() => S7TypeConverter.EncodeS5Time(TimeSpan.FromSeconds(9991), buf));
        Assert.Throws<FormatException>(() => S7TypeConverter.DecodeS5Time([0x0A, 0x00]));
    }

    [Fact]
    public async Task ClientTypedMethods_AndStructCodec_RoundTripOverServer()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(S7Options.ForCpu(S7CpuType.S7_1500, "127.0.0.1", port: server.Port));
        await client.ConnectAsync();

        await client.WriteS7StringAsync("DB1.DBB0", "MOTOR_A", maxLength: 16);
        Assert.Equal("MOTOR_A", await client.ReadS7StringAsync("DB1.DBB0", maxLength: 16));

        await client.WriteWStringAsync("DB1.DBB20", "라인#1", maxLength: 10);
        Assert.Equal("라인#1", await client.ReadWStringAsync("DB1.DBB20", maxLength: 10));

        var timestamp = new DateTime(2026, 7, 19, 14, 22, 33, 456);
        await client.WriteDateAndTimeAsync("DB1.DBB50", timestamp);
        Assert.Equal(timestamp, await client.ReadDateAndTimeAsync("DB1.DBB50"));

        var timer = TimeSpan.FromSeconds(42);
        await client.WriteS5TimeAsync("DB1.DBW60", timer);
        Assert.Equal(timer, await client.ReadS5TimeAsync("DB1.DBW60"));

        var codec = new SampleMotorCodec();
        var written = new SampleMotor(Running: true, Speed: 1450, Torque: 12.5f);
        await client.WriteStructAsync(codec, written);
        SampleMotor readBack = await client.ReadStructAsync(codec);
        Assert.Equal(written, readBack);
    }

    [Fact]
    public async Task S7PlcTagAccessor_SupportsTypedReadWriteAndNonThrowingFailures()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(S7Options.ForCpu(S7CpuType.S7_1500, "127.0.0.1", port: server.Port));
        IPlcTagAccessor accessor = new S7PlcTagAccessor(client);

        PlcReadResult<short> disconnected = await accessor.TryReadAsync<short>("DB1.DBW0");
        Assert.False(disconnected.IsSuccess);
        Assert.Equal("DeviceDisconnected", disconnected.ErrorCode);

        await client.ConnectAsync();

        Assert.True((await accessor.TryWriteAsync("DB1.DBX0.2", true)).IsSuccess);
        Assert.True((await accessor.TryReadAsync<bool>("DB1.DBX0.2")).Value);

        Assert.True((await accessor.TryWriteAsync("DB1.DBB2", (byte)0x7F)).IsSuccess);
        Assert.Equal((byte)0x7F, (await accessor.TryReadAsync<byte>("DB1.DBB2")).Value);

        Assert.True((await accessor.TryWriteAsync("DB1.DBW4", (ushort)54321)).IsSuccess);
        Assert.Equal((ushort)54321, (await accessor.TryReadAsync<ushort>("DB1.DBW4")).Value);

        Assert.True((await accessor.TryWriteAsync("DB1.DBD6", 987654321u)).IsSuccess);
        Assert.Equal(987654321u, (await accessor.TryReadAsync<uint>("DB1.DBD6")).Value);

        Assert.True((await accessor.TryWriteAsync("DB1.DBD10", 3.1415926535)).IsSuccess);
        Assert.Equal(3.1415926535, (await accessor.TryReadAsync<double>("DB1.DBD10")).Value);

        PlcReadResult<byte[]> raw = await accessor.TryReadBytesAsync("DB1.DBW4", 2);
        Assert.True(raw.IsSuccess);
        Assert.Equal((ushort)54321, BinaryPrimitives.ReadUInt16BigEndian(raw.Value));

        PlcReadResult<int> badAddr = await accessor.TryReadAsync<int>("INVALID_TAG");
        Assert.False(badAddr.IsSuccess);
        Assert.Equal("INVALID_ADDRESS", badAddr.ErrorCode);

        PlcReadResult<Guid> unsupported = await accessor.TryReadAsync<Guid>("DB1.DBB0");
        Assert.False(unsupported.IsSuccess);
        Assert.Equal("UNSUPPORTED_TYPE", unsupported.ErrorCode);

        server.InjectReturnCode(S7Area.DataBlock, 77, S7ReturnCode.ObjectDoesNotExist);
        PlcReadResult<short> plcErr = await accessor.TryReadAsync<short>("DB77.DBW0");
        Assert.False(plcErr.IsSuccess);
        Assert.Equal("HardwareFault", plcErr.ErrorCode);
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
