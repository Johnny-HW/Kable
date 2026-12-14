namespace Kable.Tests.Cases.Observability;

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PcapWriterTests
{
    [Fact]
    public async Task PcapWriter_WhenPacketsWritten_WritesValidGlobalHeaderAndPacketRecords()
    {
        var clock = TestClock.Create();
        using var ms = new MemoryStream();
        var writer = new PcapWriter(ms);

        byte[] payload1 = Encoding.ASCII.GetBytes("PING\r\n");
        byte[] payload2 = Encoding.ASCII.GetBytes("PONG\r\n");

        await writer.WritePacketAsync(payload1, clock.GetUtcNow().UtcDateTime);
        await writer.WritePacketAsync(payload2, clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime);

        byte[] bytes = ms.ToArray();

        // 1. Global Header: 24 bytes
        bytes.Length.ShouldBeGreaterThan(24);
        uint magic = BitConverter.ToUInt32(bytes, 0);
        magic.ShouldBe(0xA1B2C3D4u); // PCAP standard magic

        ushort verMajor = BitConverter.ToUInt16(bytes, 4);
        ushort verMinor = BitConverter.ToUInt16(bytes, 6);
        verMajor.ShouldBe((ushort)2);
        verMinor.ShouldBe((ushort)4);

        // 2. First Packet Header: at offset 24 (16 bytes header + 6 bytes payload)
        uint capLen1 = BitConverter.ToUInt32(bytes, 24 + 8);
        capLen1.ShouldBe((uint)payload1.Length);
    }
}
