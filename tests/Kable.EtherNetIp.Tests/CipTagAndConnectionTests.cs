namespace Kable.EtherNetIp.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core.Plc;
using Kable.EtherNetIp.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class CipTagAndConnectionTests
{
    [Fact]
    public void BuildTagEpath_DottedStructsAndArrayIndices_EncodesExpectedBytes()
    {
        byte[] simpleOdd = CipSymbolicTagCodec.BuildTagEpath("Tag");
        simpleOdd.ShouldBe(new byte[] { 0x91, 3, (byte)'T', (byte)'a', (byte)'g', 0x00 });

        byte[] complex = CipSymbolicTagCodec.BuildTagEpath("Motor.Member[2].Fault[300]");
        complex.ShouldBe(new byte[]
        {
            0x91, 5, (byte)'M', (byte)'o', (byte)'t', (byte)'o', (byte)'r', 0x00,
            0x91, 6, (byte)'M', (byte)'e', (byte)'m', (byte)'b', (byte)'e', (byte)'r',
            0x28, 2,
            0x91, 5, (byte)'F', (byte)'a', (byte)'u', (byte)'l', (byte)'t', 0x00,
            0x29, 0x00, 0x2C, 0x01
        });

        byte[] hugeIndex = CipSymbolicTagCodec.BuildTagEpath("Arr[70000]");
        hugeIndex.ShouldBe(new byte[]
        {
            0x91, 3, (byte)'A', (byte)'r', (byte)'r', 0x00,
            0x2A, 0x00, 0x70, 0x11, 0x01, 0x00
        });
    }

    [Fact]
    public void CipRoutePath_BackplaneSlot_EncodesPort1AndSlot()
    {
        CipRoutePath.BackplaneSlot(0).ShouldBe(new byte[] { 0x01, 0x00 });
        CipRoutePath.BackplaneSlot(2).ShouldBe(new byte[] { 0x01, 0x02 });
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

        (await client.ReadTagAsync<int>("Line1.Motor[2].Speed")).ShouldBe(1450);
        (await client.ReadTagAsync<bool>("Line1.Enabled")).ShouldBeTrue();
        (await client.ReadTagAsync<float>("Line1.Temp")).ShouldBe(36.5f);

        var batch = await client.ReadTagsAsync(["Line1.Motor[2].Speed", "Line1.Enabled", "Line1.Temp"]);
        batch["Line1.Motor[2].Speed"].ShouldBe(1450);
        batch["Line1.Enabled"].ShouldBe(true);
        batch["Line1.Temp"].ShouldBe(36.5f);
        server.UnconnectedSendCount.ShouldBeGreaterThanOrEqualTo(4);
    }

    [Fact]
    public async Task ReadAndWriteTag_LargePayload_FragmentsWithPartialTransfer()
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

        actual.ShouldBe(largePayload);
        server.FragmentedReadCount.ShouldBeGreaterThanOrEqualTo(1);
        server.FragmentedWriteCount.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task ConnectedMessaging_ForwardOpenAndUnitData_CompletesAndCloses()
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
        client.IsConnectedSessionOpen.ShouldBeTrue();
        server.LargeForwardOpenCount.ShouldBe(1);

        await client.WriteTagAsync("ConnectedCounter", 99);
        (await client.ReadTagAsync<int>("ConnectedCounter")).ShouldBe(99);
        server.SendUnitDataCount.ShouldBeGreaterThanOrEqualTo(2);

        await client.DisconnectAsync();
        client.IsConnectedSessionOpen.ShouldBeFalse();
        server.ForwardCloseCount.ShouldBe(1);
    }

    [Fact]
    public async Task EtherNetIpPlcTagAccessor_ValidMissingAndCanceled_ReturnsExpectedResults()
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
        write.IsSuccess.ShouldBeTrue();
        write.Value.ShouldBeTrue();

        var read = await accessor.TryReadAsync<int>("D100");
        read.IsSuccess.ShouldBeTrue();
        read.Value.ShouldBe(777);

        await client.WriteTagAsync("RawBuf", new byte[] { 10, 20, 30, 40 });
        var bytes = await accessor.TryReadBytesAsync("RawBuf", 4);
        bytes.IsSuccess.ShouldBeTrue();
        bytes.Value.ShouldBe(new byte[] { 10, 20, 30, 40 });

        var missing = await accessor.TryReadAsync<int>("MissingTag");
        missing.IsSuccess.ShouldBeFalse();
        missing.ErrorCode.ShouldNotBeNull().ShouldStartWith("CIP_");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = await accessor.TryReadAsync<int>("D100", cts.Token);
        canceled.IsSuccess.ShouldBeFalse();
        canceled.ErrorCode.ShouldBe("CANCELED");
    }
}
