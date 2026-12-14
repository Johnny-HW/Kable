namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.S7.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class S7MultiVarTests
{
    [Fact]
    public void BuildWriteVarBatchRequest_OddLengthItems_InsertsFillByteExceptAfterLast()
    {
        S7WriteItem[] items =
        [
            new(S7Area.DataBlock, 1, 0, new byte[] { 0x11 }, 0, S7TransportSize.Byte),
            new(S7Area.DataBlock, 1, 2, new byte[] { 0x22, 0x33, 0x44 }, 0, S7TransportSize.Byte),
            new(S7Area.DataBlock, 1, 6, new byte[] { 0x55, 0x66 }, 0, S7TransportSize.Byte),
            new(S7Area.DataBlock, 1, 10, new byte[] { 0x77, 0x88, 0x99 }, 0, S7TransportSize.Byte)
        ];

        S7Frame frame = S7MultiVarBuilder.BuildWriteVarBatchRequest(pduReference: 42, items);
        ReadOnlySpan<byte> pdu = frame.S7Pdu.Span;

        ushort paramLen = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(6, 2));
        ushort dataLen = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(8, 2));

        paramLen.ShouldBe((ushort)(2 + (4 * S7ProtocolConstants.S7VarSpecItemSize)));
        // Item 0: 4+1 (+1 fill) = 6; Item 1: 4+3 (+1 fill) = 8; Item 2: 4+2 = 6; Item 3 (last): 4+3 (no fill) = 7 => 27
        dataLen.ShouldBe((ushort)27);

        ReadOnlySpan<byte> data = pdu.Slice(S7ProtocolConstants.S7JobHeaderSize + paramLen, dataLen);
        data[4].ShouldBe((byte)0x11);
        data[5].ShouldBe((byte)0x00); // Fill after item 0
        data[12].ShouldBe((byte)0x44);
        data[13].ShouldBe((byte)0x00); // Fill after item 1
        data[19].ShouldBe((byte)0x66);
        data[20].ShouldBe((byte)0x00); // Item 3 header start (no fill after item 2)
        data[26].ShouldBe((byte)0x99); // Last byte with no trailing fill
    }

    [Fact]
    public void ParseReadVarBatchResponse_OddLengthItems_SkipsFillByteExceptAfterLast()
    {
        // 3 items: 1 byte (odd + fill), 3 bytes (odd + fill), 3 bytes (last odd, no fill)
        byte[] data =
        [
            (byte)S7ReturnCode.Success, (byte)S7DataTransportSize.ByteWordDWord, 0x00, 0x08, 0xAA, 0x00,
            (byte)S7ReturnCode.Success, (byte)S7DataTransportSize.ByteWordDWord, 0x00, 0x18, 0xB1, 0xB2, 0xB3, 0x00,
            (byte)S7ReturnCode.Success, (byte)S7DataTransportSize.ByteWordDWord, 0x00, 0x18, 0xC1, 0xC2, 0xC3
        ];

        byte[] pdu = new byte[S7ProtocolConstants.S7AckDataHeaderSize + 2 + data.Length];
        pdu[0] = S7ProtocolConstants.S7Magic;
        pdu[1] = (byte)S7Rosctr.AckData;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), 7);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6, 2), 2);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(8, 2), (ushort)data.Length);
        pdu[12] = (byte)S7Function.ReadVar;
        pdu[13] = 3;
        data.CopyTo(pdu.AsSpan(14));

        byte[][] parsed = S7MultiVarBuilder.ParseReadVarBatchResponse(S7Frame.CreateCotpData(pdu), 7, 3);
        parsed.Length.ShouldBe(3);
        parsed[0].ShouldBe(new byte[] { 0xAA });
        parsed[1].ShouldBe(new byte[] { 0xB1, 0xB2, 0xB3 });
        parsed[2].ShouldBe(new byte[] { 0xC1, 0xC2, 0xC3 });
    }

    [Fact]
    public async Task ReadAndWriteMultipleVars_OddLengthsAndSmallPdu_BinPacksAndRoundTrips()
    {
        await using var server = new MockS7Server { ServerMaxPduSize = 64 };
        await using var client = new S7Client(new S7Options
        {
            Host = "127.0.0.1",
            Port = server.Port,
            PduSize = 480
        });
        await client.ConnectAsync();

        S7WriteItem[] writes =
        [
            S7WriteItem.FromAddress("DB1.DBB0", new byte[] { 0x11 }),
            S7WriteItem.FromAddress("DB1.DBB2", new byte[] { 0x22, 0x33, 0x44 }),
            S7WriteItem.FromBitAddress("DB1.DBX6.5", true),
            S7WriteItem.FromAddress("MB10", new byte[] { 0x55, 0x66, 0x77, 0x88, 0x99 }),
            S7WriteItem.FromAddress("QB20", new byte[] { 0xAB, 0xCD }),
            S7WriteItem.FromAddress("DB2.DBB0", new byte[] { 0xEF })
        ];

        await client.WriteMultipleVarsAsync(writes);
        server.WriteRequestCount.ShouldBeGreaterThanOrEqualTo(2);

        S7DataItem[] reads =
        [
            S7DataItem.FromAddress("DB1.DBB0", 1),
            S7DataItem.FromAddress("DB1.DBB2", 3),
            S7DataItem.FromAddress("DB1.DBX6.5"),
            S7DataItem.FromAddress("MB10", 5),
            S7DataItem.FromAddress("QB20", 2),
            S7DataItem.FromAddress("DB2.DBB0", 1)
        ];

        IReadOnlyList<byte[]> results = await client.ReadMultipleVarsAsync(reads);
        results.Count.ShouldBe(6);
        server.ReadRequestCount.ShouldBeGreaterThanOrEqualTo(2);
        results[0].ShouldBe(new byte[] { 0x11 });
        results[1].ShouldBe(new byte[] { 0x22, 0x33, 0x44 });
        results[2].ShouldBe(new byte[] { 0x01 });
        results[3].ShouldBe(new byte[] { 0x55, 0x66, 0x77, 0x88, 0x99 });
        results[4].ShouldBe(new byte[] { 0xAB, 0xCD });
        results[5].ShouldBe(new byte[] { 0xEF });
    }

    [Fact]
    public async Task ReadMultipleVars_OversizedSingleItem_FallsBackToChunkedRead()
    {
        await using var server = new MockS7Server { ServerMaxPduSize = 64 };
        await using var client = new S7Client(new S7Options
        {
            Host = "127.0.0.1",
            Port = server.Port,
            PduSize = 480
        });
        await client.ConnectAsync();

        byte[] large = new byte[120];
        for (int i = 0; i < large.Length; i++)
        {
            large[i] = (byte)(i + 1);
        }

        await client.WriteMultipleVarsAsync(
        [
            S7WriteItem.FromAddress("DB3.DBB0", large),
            S7WriteItem.FromAddress("DB3.DBB200", new byte[] { 0x7A })
        ]);

        IReadOnlyList<byte[]> readBack = await client.ReadMultipleVarsAsync(
        [
            S7DataItem.FromAddress("DB3.DBB0", large.Length),
            S7DataItem.FromAddress("DB3.DBB200", 1)
        ]);

        readBack[0].ShouldBe(large);
        readBack[1].ShouldBe(new byte[] { 0x7A });
    }
}
