namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.S7.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class S7ClientTests
{
    [Fact]
    public async Task ConnectAndDisconnect_DefaultRackSlot_PerformsCotpAndSetupCommHandshake()
    {
        await using var server = new MockS7Server { ServerMaxPduSize = 480 };
        await using var client = new S7Client(new S7Options
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Rack = 0,
            Slot = 2,
            PduSize = 960
        });

        await client.ConnectAsync();

        client.IsConnected.ShouldBeTrue();
        client.NegotiatedPduSize.ShouldBe((ushort)480);
        server.CotpConnectCount.ShouldBe(1);
        server.SetupCommCount.ShouldBe(1);
        server.LastLocalTsap.ShouldBe((ushort)0x0100);
        server.LastRemoteTsap.ShouldBe((ushort)0x0102);

        await client.DisconnectAsync();
        client.IsConnected.ShouldBeFalse();
        client.NegotiatedPduSize.ShouldBe((ushort)0);
    }

    [Fact]
    public async Task Connect_WithTsapOverridesAndDi_UsesConfiguredTsaps()
    {
        await using var server = new MockS7Server();
        var services = new ServiceCollection();
        services.AddKableS7(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = server.Port;
            o.LocalTsap = 0x4D57;
            o.RemoteTsap = 0x4D58;
            o.PduSize = 960;
        });

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IS7Client>();

        await client.ConnectAsync();

        server.LastLocalTsap.ShouldBe((ushort)0x4D57);
        server.LastRemoteTsap.ShouldBe((ushort)0x4D58);
        client.NegotiatedPduSize.ShouldBe((ushort)480);
    }

    [Fact]
    public async Task ReadAndWriteBytes_AllS7Areas_SupportsDbFlagsInputsAndOutputs()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(new S7Options { Host = "127.0.0.1", Port = server.Port });
        await client.ConnectAsync();

        byte[] dbPayload = [0xDE, 0xAD, 0xBE, 0xEF, 0x42];
        await client.WriteBytesAsync("DB1.DBB10", dbPayload);
        (await client.ReadBytesAsync(S7Area.DataBlock, 1, 10, dbPayload.Length)).ShouldBe(dbPayload);

        byte[] flagPayload = [0x11, 0x22, 0x33];
        await client.WriteBytesAsync("MB4", flagPayload);
        (await client.ReadBytesAsync("MB4", flagPayload.Length)).ShouldBe(flagPayload);

        byte[] inputPayload = [0xAA, 0x55];
        inputPayload.CopyTo(server.GetAreaMemory(S7Area.Inputs).AsSpan(2));
        (await client.ReadBytesAsync("IB2", 2)).ShouldBe(inputPayload);

        byte[] outputPayload = [0x7E, 0x81];
        await client.WriteBytesAsync("QB5", outputPayload);
        (await client.ReadBytesAsync(S7Area.Outputs, 0, 5, 2)).ShouldBe(outputPayload);
    }

    [Fact]
    public async Task ReadAndWriteBytes_ExceedingNegotiatedPdu_ChunksAcrossMultiplePdus()
    {
        await using var server = new MockS7Server { ServerMaxPduSize = 64 };
        await using var client = new S7Client(new S7Options
        {
            Host = "127.0.0.1",
            Port = server.Port,
            PduSize = 480
        });

        await client.ConnectAsync();
        client.NegotiatedPduSize.ShouldBe((ushort)64);

        byte[] expected = new byte[200];
        for (int i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i * 7 + 3);
        }

        await client.WriteBytesAsync(S7Area.DataBlock, 5, 0, expected);
        byte[] actual = await client.ReadBytesAsync(S7Area.DataBlock, 5, 0, expected.Length);

        actual.ShouldBe(expected);
        server.WriteRequestCount.ShouldBeGreaterThan(1);
        server.ReadRequestCount.ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task TypedOperations_BigEndianValues_RoundTripAccurately()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(new S7Options { Host = "127.0.0.1", Port = server.Port });
        await client.ConnectAsync();

        await client.WriteInt16Async("DB1.DBW0", -12345);
        await client.WriteInt32Async("DB1.DBD2", 0x12345678);
        await client.WriteSingleAsync("DB1.DBD6", 3.25f);

        (await client.ReadInt16Async("DB1.DBW0")).ShouldBe((short)-12345);
        (await client.ReadInt32Async("DB1.DBD2")).ShouldBe(0x12345678);
        (await client.ReadSingleAsync("DB1.DBD6")).ShouldBe(3.25f);

        byte[] rawInt32 = await client.ReadBytesAsync("DB1.DBD2", 4);
        rawInt32.ShouldBe(new byte[] { 0x12, 0x34, 0x56, 0x78 });
        BinaryPrimitives.ReadInt32BigEndian(rawInt32).ShouldBe(0x12345678);
    }

    [Fact]
    public async Task BitOperations_TargetedBit_ModifiesOnlyTargetAndPreservesNeighbors()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(new S7Options { Host = "127.0.0.1", Port = server.Port });
        await client.ConnectAsync();

        await client.WriteBytesAsync("DB1.DBB0", new byte[] { 0b1010_0001 });
        await client.WriteBitAsync("DB1.DBX0.3", true);
        (await client.ReadBitAsync("DB1.DBX0.3")).ShouldBeTrue();
        (await client.ReadBytesAsync("DB1.DBB0", 1)).ShouldBe(new byte[] { 0b1010_1001 });

        await client.WriteBitAsync("DB1.DBX0.0", false);
        (await client.ReadBitAsync("DB1.DBX0.0")).ShouldBeFalse();
        (await client.ReadBytesAsync("DB1.DBB0", 1)).ShouldBe(new byte[] { 0b1010_1000 });

        await client.WriteBitAsync("M0.1", true);
        (await client.ReadBitAsync("M0.1")).ShouldBeTrue();

        await client.WriteBitAsync("Q1.7", true);
        (await client.ReadBitAsync("Q1.7")).ShouldBeTrue();

        server.GetAreaMemory(S7Area.Inputs)[0] = 0x01;
        (await client.ReadBitAsync("I0.0")).ShouldBeTrue();
    }

    [Fact]
    public async Task ReadBytes_PlcErrorCodes_ThrowS7ExceptionWithErrorDetails()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(new S7Options { Host = "127.0.0.1", Port = server.Port });
        await client.ConnectAsync();

        server.InjectReturnCode(S7Area.DataBlock, 99, S7ReturnCode.ObjectDoesNotExist);
        var itemEx = await Should.ThrowAsync<S7Exception>(() => client.ReadBytesAsync(S7Area.DataBlock, 99, 0, 4));
        itemEx.ReturnCode.ShouldBe(S7ReturnCode.ObjectDoesNotExist);

        server.InjectHeaderError(0x81, 0x04);
        var headerEx = await Should.ThrowAsync<S7Exception>(() => client.ReadBytesAsync("MB0", 2));
        headerEx.ErrorClass.ShouldBe((byte)0x81);
        headerEx.S7ErrorCode.ShouldBe((byte)0x04);
    }

    [Fact]
    public async Task ReadBytes_TimeoutCancellationAndDisconnect_ThrowExpectedExceptions()
    {
        await using var server = new MockS7Server();
        await using var client = new S7Client(new S7Options
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });

        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(2);
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            await Should.ThrowAsync<OperationCanceledException>(() => client.ReadBytesAsync("MB0", 4, cts.Token));
        }

        await client.DisconnectAsync();
        server.ResponseDelay = TimeSpan.Zero;
        client.DefaultTimeout = TimeSpan.FromSeconds(3);
        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(2);
        client.DefaultTimeout = TimeSpan.FromMilliseconds(100);
        await Should.ThrowAsync<DeviceTimeoutException>(() => client.ReadBytesAsync("MB0", 4));

        // Reconnect and force-drop connection from server side for Fail-Fast disconnect verification
        await client.DisconnectAsync();
        server.ResponseDelay = TimeSpan.Zero;
        client.DefaultTimeout = TimeSpan.FromSeconds(3);
        await client.ConnectAsync();

        server.DropAllClients();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => client.ReadBytesAsync("MB0", 4));
    }
}
