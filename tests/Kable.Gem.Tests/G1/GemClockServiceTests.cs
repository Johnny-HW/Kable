namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Data;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class GemClockServiceTests
{
    [Fact]
    public void S2F17_Formats16ByteAnd12ByteTimestamps()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 3, 9, 7, 5, 4, 370, TimeSpan.Zero));
        var clock = new GemClockService(tp);

        SecsItem s2f18Extended = clock.HandleS2F17();
        Assert.Equal(SecsItemFormat.Ascii, s2f18Extended.Format);
        Assert.Equal("2026030907050437", s2f18Extended.GetString());

        clock.UseExtendedFormat = false;
        SecsItem s2f18Compact = clock.HandleS2F17();
        Assert.Equal("260309070504", s2f18Compact.GetString());
    }

    [Fact]
    public void S2F31_SetsOffsetUsing16ByteAnd12ByteFormatsAndTracksElapsed()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var clock = new GemClockService(tp);

        SecsItem ack16 = clock.HandleS2F31(SecsItem.A("2026121114302550"));
        Assert.Equal((byte)0, ack16.GetBytes()[0]);
        Assert.Equal("2026121114302550", clock.HandleS2F17().GetString());

        tp.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("2026121114303550", clock.HandleS2F17().GetString());

        SecsItem ack12 = clock.HandleS2F31(SecsItem.A("270102030405"));
        Assert.Equal((byte)0, ack12.GetBytes()[0]);
        Assert.Equal("2027010203040500", clock.HandleS2F17().GetString());
    }

    [Fact]
    public void S2F31_RejectsInvalidTimestampsWithTiack1_AndThrowsOnNonAscii()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var clock = new GemClockService(tp);

        Assert.Equal((byte)1, clock.HandleS2F31(SecsItem.A("2026130100000000")).GetBytes()[0]);
        Assert.Equal((byte)1, clock.HandleS2F31(SecsItem.A("12345")).GetBytes()[0]);
        Assert.Equal((byte)1, clock.HandleS2F31(SecsItem.A("ABCDEFGHIJKLMNOP")).GetBytes()[0]);

        Assert.Throws<FormatException>(() => clock.HandleS2F31(null));
        Assert.Throws<FormatException>(() => clock.HandleS2F31(SecsItem.U4(20260101)));
    }
}
