using System;
using System.Collections.Generic;
using System.IO;
using Common.Testing.IO;
using Common.Testing.Traits;
using Kable.ProtocolPack.Loading;
using Kable.ProtocolPack.Models;
using Shouldly;
using Xunit;

namespace Kable.ProtocolPack.Tests.Loading;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ProtocolPackHardeningTests
{
    [Theory]
    [InlineData("../outside.kable.yaml")]
    [InlineData(@"..\..\outside.kable.yaml")]
    public void Save_PathTraversalInSourcePath_ThrowsProtocolPackException(string traversal)
    {
        using var scope = new TempDirectoryScope("kable-pp-sec");
        var packDir = scope.CreateDirectory("pack");
        var doc = new ProtocolPackDocument
        {
            ProtocolPackVersion = 1,
            Name = "TestPack",
            Codec = "AsciiLine",
            Commands = new List<CommandSpec>
            {
                new CommandSpec { Name = "Ping", Match = "PING", SourcePath = traversal }
            }
        };

        Should.Throw<ProtocolPackException>(() => ProtocolPackLoader.Save(packDir, doc));
        File.Exists(Path.GetFullPath(Path.Combine(packDir, traversal))).ShouldBeFalse();
    }

    [Fact]
    public void Save_RootedSourcePath_ThrowsProtocolPackException()
    {
        using var scope = new TempDirectoryScope("kable-pp-root");
        var packDir = scope.CreateDirectory("pack");
        var rootedTarget = scope.GetPath("kable-evil.yaml");
        var doc = new ProtocolPackDocument
        {
            ProtocolPackVersion = 1,
            Name = "TestPack",
            Codec = "AsciiLine",
            Commands = new List<CommandSpec>
            {
                new CommandSpec { Name = "Ping", Match = "PING", SourcePath = rootedTarget }
            }
        };

        Should.Throw<ProtocolPackException>(() => ProtocolPackLoader.Save(packDir, doc));
        File.Exists(rootedTarget).ShouldBeFalse();
    }

    [Fact]
    public void Load_Hex64BitAndFloatMapValues_PreservesTypesWithoutOverflow()
    {
        using var scope = new TempDirectoryScope("kable-pp-vals");
        scope.CreateFile("protocol.kable.yaml",
            "protocolPackVersion: 1\nname: ValPack\ncodec: ModbusTcp\n");
        scope.CreateFile(Path.Combine("maps", "m.kable.yaml"),
            "name: Mixed\ntable: holding\naddr: 10\nvalues:\n  - \"0x1A\"\n  - 5000000000\n  - 3.5\n  - true\n");

        var pack = ProtocolPackLoader.Load(scope.DirectoryPath);
        var vals = pack.Maps[0].Values;
        vals[0].ShouldBe(26);
        vals[1].ShouldBe(5000000000L);
        vals[2].ShouldBe(3.5d);
        vals[3].ShouldBe(true);
    }

    [Fact]
    public void Validate_InvalidSpecFields_ReportsAllErrors()
    {
        var doc = new ProtocolPackDocument
        {
            ProtocolPackVersion = 1,
            Name = "BadPack",
            Codec = "MelsecSlmp3E",
            Endpoint = new EndpointSpec { Port = 70000, BaudRate = -1 },
            Csharp = new CsharpSpec { Namespace = "Bad;Namespace", TypeKind = "class Evil { } //" },
            Commands = new List<CommandSpec>
            {
                new CommandSpec
                {
                    Name = "Run",
                    Match = "CMD.{batch_id}",
                    Params = new List<ParamSpec> { new ParamSpec { Name = "other", Type = "dynamic" } }
                },
                new CommandSpec { Name = "Run", Match = "CMD2" }
            },
            Maps = new List<MapSpec>
            {
                new MapSpec
                {
                    Name = "BadMap",
                    Code = "D",
                    Addr = -5,
                    Points = 0,
                    Range = new MapRangeSpec { Start = -1, Count = 0 },
                    HasScalarValue = true,
                    Value = 1
                }
            }
        };

        var errors = ProtocolPackValidator.Validate(doc);
        errors.ShouldContain(e => e.Contains("batch_id", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("Duplicate command name", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("Endpoint port", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("csharp.typeKind", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("csharp.namespace", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("unsupported type 'dynamic'", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("MELSEC map", StringComparison.Ordinal) && e.Contains("scalar 'value'", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("out-of-range addr", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("points must be positive", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("invalid range.start/count", StringComparison.Ordinal));
    }

    [Fact]
    public void DeserializeMapDocuments_MultiDocumentYaml_TracksScalarValuePerDocument()
    {
        var yaml = "name: First\ntable: holding\naddr: 1\nvalues:\n  - 10\n---\n---\nname: Second\ntable: holding\naddr: 2\nvalue: 99\n";
        var maps = ProtocolPackYaml.DeserializeMapDocuments(yaml);

        maps.Count.ShouldBe(2);
        maps[0].HasScalarValue.ShouldBeFalse();
        maps[1].HasScalarValue.ShouldBeTrue();
        maps[1].Value.ShouldNotBeNull();
    }
}
