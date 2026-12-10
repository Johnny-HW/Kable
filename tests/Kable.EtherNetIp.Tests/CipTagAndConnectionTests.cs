namespace Kable.EtherNetIp.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.EtherNetIp.Protocol;
using Xunit;

public sealed class CipTagAndConnectionTests
{
    [Fact]
    public void CipSymbolicTagCodec_EncodesDottedStructsAndArrayIndices()
    {
        byte[] simpleOdd = CipSymbolicTagCodec.BuildTagEpath("Tag");
        Assert.Equal(new byte[] { 0x91, 3, (byte)'T', (byte)'a', (byte)'g', 0x00 }, simpleOdd);

        byte[] complex = CipSymbolicTagCodec.BuildTagEpath("Motor.Member[2].Fault[300]");
        Assert.Equal(new byte[]
        {
            0x91, 5, (byte)'M', (byte)'o', (byte)'t', (byte)'o', (byte)'r', 0x00,
            0x91, 6, (byte)'M', (byte)'e', (byte)'m', (byte)'b', (byte)'e', (byte)'r',
            0x28, 2,
            0x91, 5, (byte)'F', (byte)'a', (byte)'u', (byte)'l', (byte)'t', 0x00,
            0x29, 0x00, 0x2C, 0x01
        }, complex);

        byte[] hugeIndex = CipSymbolicTagCodec.BuildTagEpath("Arr[70000]");
        Assert.Equal(new byte[]
        {
            0x91, 3, (byte)'A', (byte)'r', (byte)'r', 0x00,
            0x2A, 0x00, 0x70, 0x11, 0x01, 0x00
        }, hugeIndex);
    }

    [Fact]
    public void CipRoutePath_BackplaneSlot_EncodesPort1AndSlot()
    {
        Assert.Equal(new byte[] { 0x01, 0x00 }, CipRoutePath.BackplaneSlot(0));
        Assert.Equal(new byte[] { 0x01, 0x02 }, CipRoutePath.BackplaneSlot(2));
    }

    [Fact]
    public async Task SymbolicTagReadWrite_AndMultipleServicePacket_RoundTrip()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            RoutePath = CipRoutePath.BackplaneSlot(2)
        });

        await client.ConnectAsync();

        await client.WriteTagAsync("Line1.Motor[2].Speed", 1450);
        await client.WriteTagAsync("Line1.Enabled", true);
        await client.WriteTagAsync("Line1.Temp", 36.5f);

        Assert.Equal(1450, await client.ReadTagAsync<int>("Line1.Motor[2].Speed"));
        Assert.True(await client.ReadTagAsync<bool>("Line1.Enabled"));
        Assert.Equal(36.5f, await client.ReadTagAsync<float>("Line1.Temp"));

        var batch = await client.ReadTagsAsync(["Line1.Motor[2].Speed", "Line1.Enabled", "Line1.Temp"]);
        Assert.Equal(1450, batch["Line1.Motor[2].Speed"]);
        Assert.Equal(true, batch["Line1.Enabled"]);
        Assert.Equal(36.5f, batch["Line1.Temp"]);
        Assert.True(server.UnconnectedSendCount >= 4);
    }

    [Fact]
    public async Task FragmentedReadAndWrite_HandlesPartialTransfer0x06()
    {
        await using var server = new MockEtherNetIpServer { MaxTagFragmentBytes = 64 };
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            MaxConnectionSize = 128
        });

        await client.ConnectAsync();

        byte[] largePayload = Enumerable.Range(0, 260).Select(i => (byte)(i & 0xFF)).ToArray();
        await client.WriteTagAsync("Recipe.Blob", largePayload);
        byte[] actual = await client.ReadTagAsync<byte[]>("Recipe.Blob");

        Assert.Equal(largePayload, actual);
        Assert.True(server.FragmentedReadCount >= 1);
        Assert.True(server.FragmentedWriteCount >= 1);
    }

    [Fact]
    public async Task ConnectedMessaging_ForwardOpenLargeForwardOpenSendUnitDataAndClose()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            RoutePath = CipRoutePath.BackplaneSlot(0),
            UseConnectedMessaging = true,
            MaxConnectionSize = 4002
        });

        await client.ConnectAsync();
        Assert.True(client.IsConnectedSessionOpen);
        Assert.Equal(1, server.LargeForwardOpenCount);

        await client.WriteTagAsync("ConnectedCounter", 99);
        Assert.Equal(99, await client.ReadTagAsync<int>("ConnectedCounter"));
        Assert.True(server.SendUnitDataCount >= 2);

        await client.DisconnectAsync();
        Assert.False(client.IsConnectedSessionOpen);
        Assert.Equal(1, server.ForwardCloseCount);
    }

    [Fact]
    public async Task EtherNetIpPlcTagAccessor_ImplementsNonThrowingContractAndCancellation()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();
        IPlcTagAccessor accessor = new EtherNetIpPlcTagAccessor(client);

        var write = await accessor.TryWriteAsync("D100", 777);
        Assert.True(write.IsSuccess);
        Assert.True(write.Value);

        var read = await accessor.TryReadAsync<int>("D100");
        Assert.True(read.IsSuccess);
        Assert.Equal(777, read.Value);

        await client.WriteTagAsync("RawBuf", new byte[] { 10, 20, 30, 40 });
        var bytes = await accessor.TryReadBytesAsync("RawBuf", 4);
        Assert.True(bytes.IsSuccess);
        Assert.Equal(new byte[] { 10, 20, 30, 40 }, bytes.Value);

        var missing = await accessor.TryReadAsync<int>("MissingTag");
        Assert.False(missing.IsSuccess);
        Assert.StartsWith("CIP_", missing.ErrorCode, StringComparison.Ordinal);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = await accessor.TryReadAsync<int>("D100", cts.Token);
        Assert.False(canceled.IsSuccess);
        Assert.Equal("CANCELED", canceled.ErrorCode);
    }
}
