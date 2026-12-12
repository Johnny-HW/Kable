namespace Kable.Gem300.Tests.E142;

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using FluentAssertions;
using Kable.Gem300.E142;
using Xunit;

public sealed class E142XmlSerializerTests
{
    public static IEnumerable<object[]> RoundTripCases()
    {
        yield return [E142BinCodeFormat.Ascii, ".", new[] { ".11.", "1201", ".11." }, E142OriginLocation.UpperLeft, E142Orientation.Deg0];
        yield return [E142BinCodeFormat.Hexadecimal, "FF", new[] { "FF0101FF", "01020001", "FF0101FF" }, E142OriginLocation.LowerLeft, E142Orientation.Deg90];
        yield return [E142BinCodeFormat.Decimal, "255", new[] { "255 1 1 255", "1 2 0 1", "255 1 1 255" }, E142OriginLocation.UpperRight, E142Orientation.Deg180];
        yield return [E142BinCodeFormat.Integer2, "FFFF", new[] { "FFFF00010001FFFF", "0001000200000001", "FFFF00010001FFFF" }, E142OriginLocation.LowerRight, E142Orientation.Deg270];
    }

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void SerializeAndDeserialize_RoundTripsAcrossFormatsOriginsAndOrientations(
        E142BinCodeFormat format,
        string nullBin,
        string[] rawRows,
        E142OriginLocation origin,
        E142Orientation orientation)
    {
        IReadOnlyList<IReadOnlyList<string>> rows = [.. Array.ConvertAll(rawRows, r => E142BinGridParser.ParseRow(r, 4, format))];
        string passCode = format switch
        {
            E142BinCodeFormat.Ascii => "1",
            E142BinCodeFormat.Hexadecimal => "01",
            E142BinCodeFormat.Decimal => "1",
            _ => "0001"
        };
        string failCode = format switch
        {
            E142BinCodeFormat.Ascii => "2",
            E142BinCodeFormat.Hexadecimal => "02",
            E142BinCodeFormat.Decimal => "2",
            _ => "0002"
        };

        var mapData = new E142MapData(
            [new E142Layout("L1", 4, 3, "mm", 10.0, 10.0, 10.5, 10.5)],
            [new E142Substrate("W01", "Wafer", "LOT-1", 1, 7)],
            [
                new E142SubstrateMap(
                    "W01",
                    "L1",
                    origin,
                    orientation,
                    [
                        new E142Overlay(
                            "Primary",
                            format,
                            nullBin,
                            rows,
                            [
                                new E142BinDefinition(passCode, 7, "Pass", "Good Die", true),
                                new E142BinDefinition(failCode, 1, "Fail", "Reject Die", false)
                            ],
                            [new E142ReferenceDevice("RefA", 1, 1)],
                            "1.0")
                    ])
            ]);

        string xml = E142XmlSerializer.Serialize(mapData);
        xml.Should().Contain(E142XmlSerializer.NamespaceUri);

        using var ms = new MemoryStream();
        E142XmlSerializer.Serialize(mapData, ms);
        ms.Position = 0;

        E142MapData parsed = E142XmlSerializer.Deserialize(ms);
        parsed.Layouts.Should().ContainSingle(l => l.Columns == 4 && l.Rows == 3);
        parsed.Substrates.Should().ContainSingle(s => s.SubstrateId == "W01" && s.LotId == "LOT-1");

        E142SubstrateMap map = parsed.SubstrateMaps.Should().ContainSingle().Subject;
        map.OriginLocation.Should().Be(origin);
        map.Orientation.Should().Be(orientation);
        map.Overlays[0].ReferenceDevices.Should().ContainSingle(r => r.Name == "RefA");

        E142MapStatistics stats = E142MapAnalyzer.ComputeStatistics(map.Overlays[0], parsed.Layouts[0]);
        stats.TotalSites.Should().Be(12);
        stats.NullDies.Should().Be(4);
        stats.ActiveDies.Should().Be(8);
        stats.PassDies.Should().Be(6);
        stats.FailDies.Should().Be(1);
        stats.OtherDies.Should().Be(1);
    }

    [Theory]
    [InlineData("<!DOCTYPE MapData [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><MapData xmlns=\"urn:semi-org:xsd.E142-1.V0805.SubstrateMap\"/>", typeof(XmlException))]
    [InlineData("<WrongRoot xmlns=\"urn:semi-org:xsd.E142-1.V0805.SubstrateMap\"/>", typeof(FormatException))]
    [InlineData("<MapData xmlns=\"urn:wrong:ns\"/>", typeof(FormatException))]
    [InlineData("<MapData xmlns=\"urn:semi-org:xsd.E142-1.V0805.SubstrateMap\"><Layouts><Layout LayoutId=\"L1\"><Dimension X=\"2\" Y=\"2\"/></Layout></Layouts><SubstrateMaps><SubstrateMap SubstrateId=\"W1\" LayoutSpecifier=\"L1\" OriginLocation=\"UpperLeft\" Orientation=\"45\"><Overlay MapName=\"M1\"><BinCodeMap BinType=\"Ascii\" NullBin=\".\"><BinCode>11</BinCode><BinCode>11</BinCode></BinCodeMap></Overlay></SubstrateMap></SubstrateMaps></MapData>", typeof(FormatException))]
    [InlineData("<MapData xmlns=\"urn:semi-org:xsd.E142-1.V0805.SubstrateMap\"><Layouts><Layout LayoutId=\"L1\"><Dimension X=\"3\" Y=\"2\"/></Layout></Layouts><SubstrateMaps><SubstrateMap SubstrateId=\"W1\" LayoutSpecifier=\"L1\" OriginLocation=\"UpperLeft\" Orientation=\"0\"><Overlay MapName=\"M1\"><BinCodeMap BinType=\"Ascii\" NullBin=\".\"><BinCode>11</BinCode><BinCode>111</BinCode></BinCodeMap></Overlay></SubstrateMap></SubstrateMaps></MapData>", typeof(FormatException))]
    [InlineData("<MapData xmlns=\"urn:semi-org:xsd.E142-1.V0805.SubstrateMap\"><Layouts><Layout LayoutId=\"L1\"><Dimension X=\"2\" Y=\"2\"/></Layout></Layouts><SubstrateMaps><SubstrateMap SubstrateId=\"W1\" LayoutSpecifier=\"L1\" OriginLocation=\"UpperLeft\" Orientation=\"0\"><Overlay MapName=\"M1\"><BinCodeMap BinType=\"HexaDecimal\" NullBin=\"FF\"><BinCode>ZZ01</BinCode><BinCode>0101</BinCode></BinCodeMap></Overlay></SubstrateMap></SubstrateMaps></MapData>", typeof(FormatException))]
    public void Deserialize_RejectsDtdAndMalformedXml(string xml, Type expectedException)
    {
        Action act = () => E142XmlSerializer.Deserialize(xml);
        act.Should().Throw<Exception>().Which.Should().BeOfType(expectedException);
    }

    [Theory]
    [InlineData(E142OriginLocation.UpperLeft, 0, 0, "A")]
    [InlineData(E142OriginLocation.LowerLeft, 0, 0, "C")]
    [InlineData(E142OriginLocation.UpperRight, 0, 0, "B")]
    [InlineData(E142OriginLocation.LowerRight, 0, 0, "D")]
    [InlineData(E142OriginLocation.Center, 0, 0, "E")]
    public void CoordinateLookup_RespectsOriginLocation(
        E142OriginLocation origin,
        int x,
        int y,
        string expectedBin)
    {
        var layout = new E142Layout("L1", 3, 3);
        var overlay = new E142Overlay(
            "Test",
            E142BinCodeFormat.Ascii,
            ".",
            [["A", "1", "B"], ["2", "E", "3"], ["C", "4", "D"]],
            []);
        var map = new E142SubstrateMap("W1", "L1", origin, E142Orientation.Deg0, [overlay]);

        E142MapAnalyzer.TryGetDieBinCode(map, layout, x, y, out string? actual).Should().BeTrue();
        actual.Should().Be(expectedBin);
    }

    [Fact]
    public void MergeOverlays_ReplacesNonNullBinsAndPreservesBaseOnNull()
    {
        var layout = new E142Layout("L1", 2, 2);
        var baseOverlay = new E142Overlay(
            "Sort1",
            E142BinCodeFormat.Ascii,
            ".",
            [["1", "2"], [".", "1"]],
            [new E142BinDefinition("1", BinQuality: "Pass"), new E142BinDefinition("2", BinQuality: "Fail")]);
        var patchOverlay = new E142Overlay(
            "Inking",
            E142BinCodeFormat.Ascii,
            ".",
            [[".", "X"], ["1", "."]],
            [new E142BinDefinition("X", BinQuality: "Fail")]);

        E142Overlay merged = E142MapAnalyzer.MergeOverlays(baseOverlay, patchOverlay, layout, "Merged");
        merged.MapName.Should().Be("Merged");
        merged.BinRows[0].Should().Equal(["1", "X"]);
        merged.BinRows[1].Should().Equal(["1", "1"]);
    }
}
