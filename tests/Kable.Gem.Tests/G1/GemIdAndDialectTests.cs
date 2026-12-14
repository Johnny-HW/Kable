namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemIdAndDialectTests
{
    [Fact]
    public void GemId_SupportsNumericAndCaseSensitiveAscii_WithTryParseAndEquality()
    {
        GemId numeric = 1001u;
        GemId ascii = "CEID_LOT_START";
        GemId asciiLower = "ceid_lot_start";
        GemId numericAsText = "1001";

        numeric.IsNumeric.ShouldBeTrue();
        numeric.NumericValue.ShouldBe(1001u);
        numeric.Text.ShouldBeNull();
        numeric.ToString().ShouldBe("1001");

        ascii.IsNumeric.ShouldBeFalse();
        ascii.NumericValue.ShouldBe(0u);
        ascii.Text.ShouldBe("CEID_LOT_START");
        ascii.ToString().ShouldBe("CEID_LOT_START");

        asciiLower.ShouldNotBe(ascii);
        asciiLower.GetHashCode().ShouldNotBe(ascii.GetHashCode());
        numericAsText.ShouldNotBe(numeric);
        ascii.ShouldBe(new GemId("CEID_LOT_START"));
        numeric.ShouldBe(new GemId(1001u));

        (GemId.TryParse("2048", out GemId parsedNum)).ShouldBeTrue();
        parsedNum.IsNumeric.ShouldBeTrue();
        parsedNum.NumericValue.ShouldBe(2048u);

        (GemId.TryParse("CEID_LOT_START", out GemId parsedText)).ShouldBeTrue();
        parsedText.IsNumeric.ShouldBeFalse();
        parsedText.Text.ShouldBe("CEID_LOT_START");

        (GemId.TryParse(null, out _)).ShouldBeFalse();
        (GemId.TryParse("   ", out _)).ShouldBeFalse();
    }

    [Fact]
    public void GemIdCodec_RoundtripsNumericAndSymbolicAsciiIds()
    {
        GemId numeric = 4200u;
        SecsItem u4 = GemIdCodec.Encode(numeric, GemIdFormat.U4);
        u4.Format.ShouldBe(SecsItemFormat.U4);
        GemIdCodec.Decode(u4).ShouldBe(numeric);

        SecsItem u2 = GemIdCodec.Encode(numeric, GemIdFormat.U2);
        u2.Format.ShouldBe(SecsItemFormat.U2);
        GemIdCodec.Decode(u2).ShouldBe(numeric);

        SecsItem asciiNum = GemIdCodec.Encode(numeric, GemIdFormat.Ascii);
        asciiNum.Format.ShouldBe(SecsItemFormat.Ascii);
        asciiNum.GetString().ShouldBe("4200");
        GemIdCodec.Decode(asciiNum).ShouldBe(new GemId("4200"));

        GemId symbolic = "CEID_LOT_START";
        SecsItem symEncoded = GemIdCodec.Encode(symbolic, GemIdFormat.U4);
        symEncoded.Format.ShouldBe(SecsItemFormat.Ascii);
        GemIdCodec.Decode(symEncoded).ShouldBe(symbolic);

        GemIdCodec.Decode(SecsItem.U1(7)).ShouldBe(new GemId(7u));
        GemIdCodec.Decode(SecsItem.I2(8)).ShouldBe(new GemId(8u));
        GemIdCodec.Decode(SecsItem.I4(9)).ShouldBe(new GemId(9u));
        Should.Throw<FormatException>(() => GemIdCodec.Decode(SecsItem.I4(-1)));
        Should.Throw<FormatException>(() => GemIdCodec.Decode(SecsItem.L()));
        Should.Throw<OverflowException>(() => GemIdCodec.Encode(new GemId(70_000u), GemIdFormat.U2));
    }

    [Fact]
    public void GemDialectOptions_DefaultsAndSnapshot_AreIsolated()
    {
        var opts = new GemDialectOptions();
        opts.IdFormat.ShouldBe(GemIdFormat.U4);
        opts.ClockFormat.ShouldBe(GemClockFormat.Format16);
        opts.S6F11RequireReply.ShouldBeTrue();
        opts.ReportDefinitionPolicy.ShouldBe(GemReportDefinitionPolicy.Overwrite);
        opts.AutoInitiateS1F13.ShouldBeTrue();
        opts.StrictDeviceIdValidation.ShouldBeFalse();

        GemDialectOptions snap = opts.Snapshot();
        opts.IdFormat = GemIdFormat.U2;
        opts.ClockFormat = GemClockFormat.Format12;
        opts.S6F11RequireReply = false;
        opts.ReportDefinitionPolicy = GemReportDefinitionPolicy.Merge;
        opts.AutoInitiateS1F13 = false;
        opts.StrictDeviceIdValidation = true;

        snap.IdFormat.ShouldBe(GemIdFormat.U4);
        snap.ClockFormat.ShouldBe(GemClockFormat.Format16);
        snap.S6F11RequireReply.ShouldBeTrue();
        snap.ReportDefinitionPolicy.ShouldBe(GemReportDefinitionPolicy.Overwrite);
        snap.AutoInitiateS1F13.ShouldBeTrue();
        snap.StrictDeviceIdValidation.ShouldBeFalse();
    }

    [Fact]
    public void GemFabProfiles_ProduceDistinct200mmAnd300mmConfigurations()
    {
        GemOptions fab200 = GemFabProfiles.Fab200mm();
        fab200.Dialect.IdFormat.ShouldBe(GemIdFormat.U2);
        fab200.Dialect.ClockFormat.ShouldBe(GemClockFormat.Format12);
        fab200.Dialect.EnableGem300.ShouldBeFalse();
        fab200.Dialect.EnableFormattedRecipes.ShouldBeFalse();
        fab200.Dialect.EnableEnhancedRemoteCommands.ShouldBeFalse();
        fab200.Dialect.EnableFdcTrace.ShouldBeFalse();

        GemOptions fab300 = GemFabProfiles.Fab300mm();
        fab300.Dialect.IdFormat.ShouldBe(GemIdFormat.U4);
        fab300.Dialect.ClockFormat.ShouldBe(GemClockFormat.Format16);
        fab300.Dialect.EnableGem300.ShouldBeTrue();
        fab300.Dialect.EnableFormattedRecipes.ShouldBeTrue();
        fab300.Dialect.EnableEnhancedRemoteCommands.ShouldBeTrue();
        fab300.Dialect.EnableFdcTrace.ShouldBeTrue();
    }

    [Fact]
    public void GemRoleBindingMap_MaintainsThreadSafeBidirectionalMappings()
    {
        var map = new GemRoleBindingMap();
        map.Bind(GemSemanticRoles.Clock, 1001u);
        map.Bind(GemSemanticRoles.E87.CarrierArrived, "CEID_CARRIER_ARRIVED");

        map.Count.ShouldBe(2);
        (map.TryGetId(GemSemanticRoles.Clock, out GemId clockId)).ShouldBeTrue();
        clockId.ShouldBe(new GemId(1001u));
        (map.TryGetRole("CEID_CARRIER_ARRIVED", out string? role)).ShouldBeTrue();
        role.ShouldBe(GemSemanticRoles.E87.CarrierArrived);

        // Rebinding role to a new ID cleans up old reverse mapping
        map.Bind(GemSemanticRoles.Clock, 5001u);
        (map.TryGetRole(1001u, out _)).ShouldBeFalse();
        (map.TryGetRole(5001u, out string? reboundRole)).ShouldBeTrue();
        reboundRole.ShouldBe(GemSemanticRoles.Clock);

        // Rebinding ID to a new role cleans up old forward mapping
        map.Bind(GemSemanticRoles.ControlState, 5001u);
        (map.TryGetId(GemSemanticRoles.Clock, out _)).ShouldBeFalse();
        (map.TryGetId(GemSemanticRoles.ControlState, out GemId ctrlId)).ShouldBeTrue();
        ctrlId.ShouldBe(new GemId(5001u));

        map.UnbindId(5001u).ShouldBeTrue();
        (map.TryGetId(GemSemanticRoles.ControlState, out _)).ShouldBeFalse();
    }
}
