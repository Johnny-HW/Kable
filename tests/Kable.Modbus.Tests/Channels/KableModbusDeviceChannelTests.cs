using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Channels;
using Kable.Core;
using Shouldly;
using Xunit;

namespace Kable.Tests.Channels;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class KableModbusDeviceChannelTests
{
    [Fact]
    public async Task Lifecycle_OpenAndClose_ControlsConnection()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory, "TEST_UNIT");

        channel.IsOpen.ShouldBeFalse();

        await channel.OpenAsync();
        channel.IsOpen.ShouldBeTrue();
        factory.ConnectCount.ShouldBe(1);

        await channel.CloseAsync();
        channel.IsOpen.ShouldBeFalse();
        factory.Context.IsDisposed.ShouldBeTrue();
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_WhenNotOpen_ThrowsInvalidOperationException()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory, "TEST_UNIT");

        await Should.ThrowAsync<InvalidOperationException>(async () =>
        {
            await channel.SendAndReceiveFrameAsync([0x01, 0x05, 0x00, 0x00, 0xFF, 0x00], TimeSpan.FromSeconds(1));
        });
    }

    [Fact]
    public async Task SendAndReceiveFrameAsync_ValidPdu_EncodesAndReturnsDecodedPdu()
    {
        var factory = new MockTestConnectionFactory();
        await using var channel = new KableModbusDeviceChannel(factory, "TEST_UNIT");
        await channel.OpenAsync();

        byte[] requestPdu = [0x01, 0x05, 0x00, 0x01, 0xFF, 0x00];

        // Background server simulation: read sent frame (with CRC) and echo response
        var serverTask = Task.Run(async () =>
        {
            var readResult = await factory.Context.TestOutputReader.ReadAsync();
            var buffer = readResult.Buffer;
            buffer.Length.ShouldBeGreaterThanOrEqualTo(8); // 6 bytes PDU + 2 bytes CRC
            factory.Context.TestOutputReader.AdvanceTo(buffer.End);

            // Server responds with echo + valid CRC:
            byte[] responseWithCrc = new byte[requestPdu.Length + 2];
            Kable.Core.Checksums.Crc16Modbus.Append(requestPdu, responseWithCrc);
            await factory.Context.TestInputWriter.WriteAsync(responseWithCrc);
            await factory.Context.TestInputWriter.FlushAsync();
        });

        var response = await channel.SendAndReceiveFrameAsync(requestPdu, TimeSpan.FromSeconds(2));

        byte[] expectedFullFrame = new byte[requestPdu.Length + 2];
        Kable.Core.Checksums.Crc16Modbus.Append(requestPdu, expectedFullFrame);
        response.ShouldBe(expectedFullFrame);
        await serverTask;
    }
}
