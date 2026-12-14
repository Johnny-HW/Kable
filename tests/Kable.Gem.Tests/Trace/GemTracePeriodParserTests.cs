namespace Kable.Gem.Tests.Trace;

using System;
using Kable.Gem.Trace;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemTracePeriodParserTests
{
    [Theory]
    [InlineData("000001", 1_000)]
    [InlineData("000100", 60_000)]
    [InlineData("010000", 3_600_000)]
    [InlineData("010203", 3_723_000)]
    [InlineData("235959", 86_399_000)]
    [InlineData("000000", 0)]
    [InlineData("00000001", 10)]
    [InlineData("00000050", 500)]
    [InlineData("00000125", 1_250)]
    [InlineData("01020345", 3_723_450)]
    [InlineData("23595999", 86_399_990)]
    [InlineData("00000000", 0)]
    public void TryParse_ValidDsper_ReturnsExpectedTimeSpan(string dsper, long expectedMs)
    {
        bool parsed = GemTracePeriodParser.TryParse(dsper, out TimeSpan period);

        parsed.ShouldBeTrue();
        period.ShouldBe(TimeSpan.FromMilliseconds(expectedMs));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("240000")]
    [InlineData("250000")]
    [InlineData("006000")]
    [InlineData("000060")]
    [InlineData("00000a")]
    [InlineData("ab0000")]
    [InlineData("-00001")]
    [InlineData("000001 ")]
    public void TryParse_InvalidDsper_ReturnsFalse(string? dsper)
    {
        bool parsed = GemTracePeriodParser.TryParse(dsper, out TimeSpan period);

        parsed.ShouldBeFalse();
        period.ShouldBe(default);
    }
}
