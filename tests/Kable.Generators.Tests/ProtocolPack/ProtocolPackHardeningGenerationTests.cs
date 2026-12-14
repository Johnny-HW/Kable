namespace Kable.Generators.Tests.ProtocolPack;

using System;
using System.Collections.Immutable;
using System.Linq;
using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ProtocolPackHardeningGenerationTests
{
    [Fact]
    public void RootLevelPack_CommandsAndMaps_BindsWithoutOrphans()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                "protocol.kable.yaml",
                "protocolPackVersion: 1\nname: RootPack\ncodec: AsciiLine\ncsharp:\n  namespace: Root.Protocol\n"),
            new InMemoryAdditionalText(
                "commands/ping.kable.yaml",
                "name: Ping\nmatch: \"PING\\t{class}\"\nparams:\n  - name: class\n    type: string\n" +
                "ok:\n  replies:\n    - ACK\nerrors:\n  - name: Err2\n  - name: Err\n  - name: Err\n"));

        var run = PackGeneratorTestHost.Run(files);
        run.Diagnostics.ShouldBeEmpty();

        var assembly = PackGeneratorTestHost.Emit(run);
        var cmdType = assembly.GetType("Root.Protocol.PingCommand");
        cmdType.ShouldNotBeNull();
        var cmd = Activator.CreateInstance(cmdType!, "A");
        var wire = (string)cmdType!.GetMethod("FormatWireMessage")!.Invoke(cmd, null)!;
        wire.ShouldBe("PING\tA");

        var replyType = assembly.GetType("Root.Protocol.PingReply");
        replyType.ShouldNotBeNull();
        var names = Enum.GetNames(replyType!);
        foreach (var expected in new[] { "Ok", "Err2", "Err", "Err3", "Unmatched" })
        {
            names.ShouldContain(expected);
        }
    }

    [Fact]
    public void MapConstants_SuffixedCollision_ResolvesUniqueNames()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                @"C:\packs\DupMaps\protocol.kable.yaml",
                "protocolPackVersion: 1\nname: DupMaps\ncodec: ModbusTcp\ncsharp:\n  namespace: Dup.Protocol\n"),
            new InMemoryAdditionalText(
                @"C:\packs\DupMaps\maps\m.kable.yaml",
                "name: Foo3\ntable: holding\naddr: 1\nvalues: [1]\n---\n" +
                "name: Foo\ntable: holding\naddr: 2\nvalues: [1]\n---\n" +
                "name: Foo\ntable: holding\naddr: 3\nvalues: [1]\n"));

        var run = PackGeneratorTestHost.Run(files);
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        var assembly = PackGeneratorTestHost.Emit(run);
        var mapsType = assembly.GetType("Dup.Protocol.DupMapsMaps");
        mapsType.ShouldNotBeNull();
        mapsType!.GetField("Foo3Addr")!.GetRawConstantValue().ShouldBe(1);
        mapsType.GetField("FooAddr")!.GetRawConstantValue().ShouldBe(2);
        mapsType.GetField("Foo4Addr")!.GetRawConstantValue().ShouldBe(3);
    }

    [Fact]
    public void TypeKindCodeInjection_InvalidYaml_IsRejectedByValidationDiagnostic()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                @"C:\packs\Inject\protocol.kable.yaml",
                "protocolPackVersion: 1\nname: Inject\ncodec: AsciiLine\ncsharp:\n  namespace: Inj.Protocol\n  typeKind: \"class Bad {} //\"\n"),
            new InMemoryAdditionalText(
                @"C:\packs\Inject\commands\a.kable.yaml",
                "name: A\nmatch: A\n"));

        var run = PackGeneratorTestHost.Run(files);
        run.Diagnostics.ShouldContain(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(null).Contains("typeKind"));
    }
}
