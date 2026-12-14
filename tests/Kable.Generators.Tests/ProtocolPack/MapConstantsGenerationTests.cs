namespace Kable.Generators.Tests.ProtocolPack;

using System.Collections.Immutable;
using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class MapConstantsGenerationTests
{
    [Fact]
    public void ModbusMaps_ProtocolPackYaml_EmitsAddressAndLengthConstants()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                @"C:\packs\ABB-TALYS\protocol.kable.yaml",
                @"protocolPackVersion: 1
name: ABB-TALYS
codec: ModbusTcp
endpoint:
  transport: Tcp
  role: Server
  host: 127.0.0.1
  port: 502
unitId: 1
csharp:
  namespace: Cm.Abb.Protocol
"),
            new InMemoryAdditionalText(
                @"C:\packs\ABB-TALYS\maps\holding.kable.yaml",
                @"name: StatusBlock
table: holding
addr: 100
values:
  - 1
  - 0
  - 42
---
name: Spare
table: holding
range:
  start: 200
  count: 16
fill: 0
"));

        var run = PackGeneratorTestHost.Run(files);
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var sources = string.Join(Environment.NewLine, PackGeneratorTestHost.GeneratedSources(run));
        sources.ShouldContain("class ABBTALYSMaps");
        sources.ShouldContain("StatusBlockAddr = 100");
        sources.ShouldContain("StatusBlockLength = 3");
        sources.ShouldContain("SpareAddr = 200");
        sources.ShouldContain("SpareLength = 16");
        sources.ShouldNotContain("ReadHolding");
        sources.ShouldNotContain("WriteSingle");
    }

    [Fact]
    public void MelsecMaps_ProtocolPackYaml_EmitsCodeAndAddressConstants()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                @"C:\packs\Line-PLC\protocol.kable.yaml",
                @"protocolPackVersion: 1
name: Line-PLC
codec: MelsecSlmp3E
endpoint:
  transport: Tcp
  role: Server
  host: 127.0.0.1
  port: 5000
csharp:
  namespace: LinePlc.Protocol
"),
            new InMemoryAdditionalText(
                @"C:\packs\Line-PLC\maps\D.kable.yaml",
                @"name: DataBlock
code: D
addr: 1000
points: 8
values:
  - 0
  - 0
"));

        var run = PackGeneratorTestHost.Run(files);
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var sources = string.Join(Environment.NewLine, PackGeneratorTestHost.GeneratedSources(run));
        sources.ShouldContain("class LinePLCMaps");
        sources.ShouldContain("DataBlockAddr = 1000");
        sources.ShouldContain("DataBlockLength = 8");
        sources.ShouldContain("DataBlockCode = \"D\"");
    }
}
