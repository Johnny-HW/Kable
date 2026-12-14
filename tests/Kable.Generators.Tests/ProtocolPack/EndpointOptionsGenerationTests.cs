namespace Kable.Generators.Tests.ProtocolPack;

using System.Collections.Immutable;
using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class EndpointOptionsGenerationTests
{
    [Fact]
    public void MassHunter_CreateDeviceOptions_UsesEndpointPort9000()
    {
        var run = PackGeneratorTestHost.Run(PackGeneratorTestHost.LoadMassHunter());
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        var assembly = PackGeneratorTestHost.Emit(run);
        var type = assembly.GetType("Icpms.MassHunter.Protocol.MassHunter7700Protocol");
        type.ShouldNotBeNull();

        var options = type!.GetMethod("CreateDeviceOptions")!.Invoke(null, null);
        options.ShouldNotBeNull();
        options!.GetType().GetProperty("Port")!.GetValue(options).ShouldBe(9000);
        options.GetType().GetProperty("Host")!.GetValue(options).ShouldBe("127.0.0.1");
        options.GetType().GetProperty("Transport")!.GetValue(options).ShouldBe("Tcp");
    }

    [Fact]
    public void MassHunter_ProtocolClass_ExposesAsciiLineCodecConstant()
    {
        var run = PackGeneratorTestHost.Run(PackGeneratorTestHost.LoadMassHunter());
        PackGeneratorTestHost.GeneratedSources(run)
            .ShouldContain(s => s.Contains("class MassHunter7700Protocol") &&
                          s.Contains("public const string Codec = \"AsciiLine\""));
    }

    [Fact]
    public void SerialEndpoint_ProtocolPackYaml_SeedsSerialFields()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                @"C:\packs\SerialPack\protocol.kable.yaml",
                @"protocolPackVersion: 1
name: SerialPack
codec: AsciiLine
endpoint:
  transport: Serial
  role: Server
  portName: COM4
  baudRate: 115200
  parity: Even
  dataBits: 7
  stopBits: Two
csharp:
  namespace: Serial.Protocol
"));

        var run = PackGeneratorTestHost.Run(files);
        var assembly = PackGeneratorTestHost.Emit(run);
        var type = assembly.GetType("Serial.Protocol.SerialPackProtocol");
        var options = type!.GetMethod("CreateDeviceOptions")!.Invoke(null, null);
        options!.GetType().GetProperty("Transport")!.GetValue(options).ShouldBe("Serial");
        options.GetType().GetProperty("PortName")!.GetValue(options).ShouldBe("COM4");
        options.GetType().GetProperty("BaudRate")!.GetValue(options).ShouldBe(115200);
        options.GetType().GetProperty("Parity")!.GetValue(options).ShouldBe("Even");
        options.GetType().GetProperty("DataBits")!.GetValue(options).ShouldBe(7);
        options.GetType().GetProperty("StopBits")!.GetValue(options).ShouldBe("Two");
    }

    [Fact]
    public void NamedPipeEndpoint_ProtocolPackYaml_SeedsPipeFields()
    {
        var files = ImmutableArray.Create<AdditionalText>(
            new InMemoryAdditionalText(
                @"C:\packs\PipePack\protocol.kable.yaml",
                @"protocolPackVersion: 1
name: PipePack
codec: AsciiLine
endpoint:
  transport: NamedPipe
  role: Client
  pipeName: kable_pipe
  serverName: .
csharp:
  namespace: Pipe.Protocol
"));

        var run = PackGeneratorTestHost.Run(files);
        var assembly = PackGeneratorTestHost.Emit(run);
        var type = assembly.GetType("Pipe.Protocol.PipePackProtocol");
        var options = type!.GetMethod("CreateDeviceOptions")!.Invoke(null, null);
        options!.GetType().GetProperty("Transport")!.GetValue(options).ShouldBe("NamedPipe");
        options.GetType().GetProperty("PipeName")!.GetValue(options).ShouldBe("kable_pipe");
        options.GetType().GetProperty("ServerName")!.GetValue(options).ShouldBe(".");
    }
}
