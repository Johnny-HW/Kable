namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemIdAndDialectTests
{
    [Fact]
    public void GemId_SupportsNumericAndCaseSensitiveAscii_WithTryParseAndEquality()
    {
        GemId numeric = 1001u;
        GemId ascii = "CEID_LOT_START";
        GemId asciiLower = "ceid_lot_start";
        GemId numericAsText = "1001";

        Assert.True(numeric.IsNumeric);
        Assert.Equal(1001u, numeric.NumericValue);
        Assert.Null(numeric.Text);
        Assert.Equal("1001", numeric.ToString());

        Assert.False(ascii.IsNumeric);
        Assert.Equal(0u, ascii.NumericValue);
        Assert.Equal("CEID_LOT_START", ascii.Text);
        Assert.Equal("CEID_LOT_START", ascii.ToString());

        Assert.NotEqual(ascii, asciiLower);
        Assert.NotEqual(ascii.GetHashCode(), asciiLower.GetHashCode());
        Assert.NotEqual(numeric, numericAsText);
        Assert.Equal(new GemId("CEID_LOT_START"), ascii);
        Assert.Equal(new GemId(1001u), numeric);

        Assert.True(GemId.TryParse("2048", out GemId parsedNum));
        Assert.True(parsedNum.IsNumeric);
        Assert.Equal(2048u, parsedNum.NumericValue);

        Assert.True(GemId.TryParse("CEID_LOT_START", out GemId parsedText));
        Assert.False(parsedText.IsNumeric);
        Assert.Equal("CEID_LOT_START", parsedText.Text);

        Assert.False(GemId.TryParse(null, out _));
        Assert.False(GemId.TryParse("   ", out _));
    }

    [Fact]
    public void GemIdCodec_RoundtripsNumericAndSymbolicAsciiIds()
    {
        GemId numeric = 4200u;
        SecsItem u4 = GemIdCodec.Encode(numeric, GemIdFormat.U4);
        Assert.Equal(SecsItemFormat.U4, u4.Format);
        Assert.Equal(numeric, GemIdCodec.Decode(u4));

        SecsItem u2 = GemIdCodec.Encode(numeric, GemIdFormat.U2);
        Assert.Equal(SecsItemFormat.U2, u2.Format);
        Assert.Equal(numeric, GemIdCodec.Decode(u2));

        SecsItem asciiNum = GemIdCodec.Encode(numeric, GemIdFormat.Ascii);
        Assert.Equal(SecsItemFormat.Ascii, asciiNum.Format);
        Assert.Equal("4200", asciiNum.GetString());
        Assert.Equal(new GemId("4200"), GemIdCodec.Decode(asciiNum));

        GemId symbolic = "CEID_LOT_START";
        SecsItem symEncoded = GemIdCodec.Encode(symbolic, GemIdFormat.U4);
        Assert.Equal(SecsItemFormat.Ascii, symEncoded.Format);
        Assert.Equal(symbolic, GemIdCodec.Decode(symEncoded));

        Assert.Equal(new GemId(7u), GemIdCodec.Decode(SecsItem.U1(7)));
        Assert.Equal(new GemId(8u), GemIdCodec.Decode(SecsItem.I2(8)));
        Assert.Equal(new GemId(9u), GemIdCodec.Decode(SecsItem.I4(9)));
        Assert.Throws<FormatException>(() => GemIdCodec.Decode(SecsItem.I4(-1)));
        Assert.Throws<FormatException>(() => GemIdCodec.Decode(SecsItem.L()));
        Assert.Throws<OverflowException>(() => GemIdCodec.Encode(new GemId(70_000u), GemIdFormat.U2));
    }

    [Fact]
    public void GemDialectOptions_DefaultsAndSnapshot_AreIsolated()
    {
        var opts = new GemDialectOptions();
        Assert.Equal(GemIdFormat.U4, opts.IdFormat);
        Assert.Equal(GemClockFormat.Format16, opts.ClockFormat);
        Assert.True(opts.S6F11RequireReply);
        Assert.Equal(GemReportDefinitionPolicy.Overwrite, opts.ReportDefinitionPolicy);
        Assert.True(opts.AutoInitiateS1F13);
        Assert.False(opts.StrictDeviceIdValidation);

        GemDialectOptions snap = opts.Snapshot();
        opts.IdFormat = GemIdFormat.U2;
        opts.ClockFormat = GemClockFormat.Format12;
        opts.S6F11RequireReply = false;
        opts.ReportDefinitionPolicy = GemReportDefinitionPolicy.Merge;
        opts.AutoInitiateS1F13 = false;
        opts.StrictDeviceIdValidation = true;

        Assert.Equal(GemIdFormat.U4, snap.IdFormat);
        Assert.Equal(GemClockFormat.Format16, snap.ClockFormat);
        Assert.True(snap.S6F11RequireReply);
        Assert.Equal(GemReportDefinitionPolicy.Overwrite, snap.ReportDefinitionPolicy);
        Assert.True(snap.AutoInitiateS1F13);
        Assert.False(snap.StrictDeviceIdValidation);
    }

    [Fact]
    public void GemFabProfiles_ProduceDistinct200mmAnd300mmConfigurations()
    {
        GemOptions fab200 = GemFabProfiles.Fab200mm();
        Assert.Equal(GemIdFormat.U2, fab200.Dialect.IdFormat);
        Assert.Equal(GemClockFormat.Format12, fab200.Dialect.ClockFormat);
        Assert.False(fab200.Dialect.EnableGem300);
        Assert.False(fab200.Dialect.EnableFormattedRecipes);
        Assert.False(fab200.Dialect.EnableEnhancedRemoteCommands);
        Assert.False(fab200.Dialect.EnableFdcTrace);

        GemOptions fab300 = GemFabProfiles.Fab300mm();
        Assert.Equal(GemIdFormat.U4, fab300.Dialect.IdFormat);
        Assert.Equal(GemClockFormat.Format16, fab300.Dialect.ClockFormat);
        Assert.True(fab300.Dialect.EnableGem300);
        Assert.True(fab300.Dialect.EnableFormattedRecipes);
        Assert.True(fab300.Dialect.EnableEnhancedRemoteCommands);
        Assert.True(fab300.Dialect.EnableFdcTrace);
    }

    [Fact]
    public void GemRoleBindingMap_MaintainsThreadSafeBidirectionalMappings()
    {
        var map = new GemRoleBindingMap();
        map.Bind(GemSemanticRoles.Clock, 1001u);
        map.Bind(GemSemanticRoles.E87.CarrierArrived, "CEID_CARRIER_ARRIVED");

        Assert.Equal(2, map.Count);
        Assert.True(map.TryGetId(GemSemanticRoles.Clock, out GemId clockId));
        Assert.Equal(new GemId(1001u), clockId);
        Assert.True(map.TryGetRole("CEID_CARRIER_ARRIVED", out string? role));
        Assert.Equal(GemSemanticRoles.E87.CarrierArrived, role);

        // Rebinding role to a new ID cleans up old reverse mapping
        map.Bind(GemSemanticRoles.Clock, 5001u);
        Assert.False(map.TryGetRole(1001u, out _));
        Assert.True(map.TryGetRole(5001u, out string? reboundRole));
        Assert.Equal(GemSemanticRoles.Clock, reboundRole);

        // Rebinding ID to a new role cleans up old forward mapping
        map.Bind(GemSemanticRoles.ControlState, 5001u);
        Assert.False(map.TryGetId(GemSemanticRoles.Clock, out _));
        Assert.True(map.TryGetId(GemSemanticRoles.ControlState, out GemId ctrlId));
        Assert.Equal(new GemId(5001u), ctrlId);

        Assert.True(map.UnbindId(5001u));
        Assert.False(map.TryGetId(GemSemanticRoles.ControlState, out _));
    }
}
