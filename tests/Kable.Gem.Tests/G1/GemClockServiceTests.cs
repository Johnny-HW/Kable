namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Data;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemClockServiceTests
{
    [Fact]
    public void S2F17_Formats16ByteAnd12ByteTimestamps()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 3, 9, 7, 5, 4, 370, TimeSpan.Zero));
        var clock = new GemClockService(tp);

        SecsItem s2f18Extended = clock.HandleS2F17();
        s2f18Extended.Format.ShouldBe(SecsItemFormat.Ascii);
        s2f18Extended.GetString().ShouldBe("2026030907050437");

        clock.UseExtendedFormat = false;
        SecsItem s2f18Compact = clock.HandleS2F17();
        s2f18Compact.GetString().ShouldBe("260309070504");
    }

    [Fact]
    public void S2F31_SetsOffsetUsing16ByteAnd12ByteFormatsAndTracksElapsed()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var clock = new GemClockService(tp);

        SecsItem ack16 = clock.HandleS2F31(SecsItem.A("2026121114302550"));
        ack16.GetBytes()[0].ShouldBe((byte)0);
        clock.HandleS2F17().GetString().ShouldBe("2026121114302550");

        tp.Advance(TimeSpan.FromSeconds(10));
        clock.HandleS2F17().GetString().ShouldBe("2026121114303550");

        SecsItem ack12 = clock.HandleS2F31(SecsItem.A("270102030405"));
        ack12.GetBytes()[0].ShouldBe((byte)0);
        clock.HandleS2F17().GetString().ShouldBe("2027010203040500");
    }

    [Fact]
    public void S2F31_RejectsInvalidTimestampsWithTiack1_AndThrowsOnNonAscii()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var clock = new GemClockService(tp);

        clock.HandleS2F31(SecsItem.A("2026130100000000")).GetBytes()[0].ShouldBe((byte)1);
        clock.HandleS2F31(SecsItem.A("12345")).GetBytes()[0].ShouldBe((byte)1);
        clock.HandleS2F31(SecsItem.A("ABCDEFGHIJKLMNOP")).GetBytes()[0].ShouldBe((byte)1);

        Should.Throw<FormatException>(() => clock.HandleS2F31(null));
        Should.Throw<FormatException>(() => clock.HandleS2F31(SecsItem.U4(20260101)));
    }
}
