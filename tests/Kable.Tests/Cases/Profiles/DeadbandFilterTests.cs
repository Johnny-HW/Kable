using Kable.Engine.Profiles;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

namespace Kable.Tests.Cases.Profiles;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class DeadbandFilterTests
{
    [Fact]
    public void DeadbandFilter_Double_ShouldFilterMinorJitter()
    {
        var filter = new DeadbandFilter<double>(0.5);

        // First value always passes
        filter.ShouldPublish(100.0, out var val1).ShouldBeTrue();
        val1.ShouldBe(100.0);

        // Minor change within deadband (< 0.5) should be suppressed
        filter.ShouldPublish(100.3, out _).ShouldBeFalse();
        filter.ShouldPublish(100.49, out _).ShouldBeFalse();
        filter.LastPublishedValue.ShouldBe(100.0);

        // Exceeding deadband should pass and update baseline
        filter.ShouldPublish(100.6, out var val2).ShouldBeTrue();
        val2.ShouldBe(100.6);
        filter.LastPublishedValue.ShouldBe(100.6);
    }

    [Fact]
    public void DeadbandFilter_Int_ShouldFilterSmallChanges()
    {
        var filter = new DeadbandFilter<int>(5);

        filter.ShouldPublish(10, out _).ShouldBeTrue();
        filter.ShouldPublish(14, out _).ShouldBeFalse();
        filter.ShouldPublish(8, out _).ShouldBeFalse();

        // +6 diff
        filter.ShouldPublish(16, out var val).ShouldBeTrue();
        val.ShouldBe(16);
    }

    [Fact]
    public void DeadbandFilter_Reset_ClearsBaseline()
    {
        var filter = new DeadbandFilter<double>(1.0);

        filter.ShouldPublish(50.0, out _);
        filter.HasValue.ShouldBeTrue();

        filter.Reset();
        filter.HasValue.ShouldBeFalse();

        // After reset, 50.2 will pass because it's considered first value
        filter.ShouldPublish(50.2, out var val).ShouldBeTrue();
        val.ShouldBe(50.2);
    }
}
