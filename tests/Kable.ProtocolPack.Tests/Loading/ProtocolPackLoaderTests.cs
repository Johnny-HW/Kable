using System.Globalization;
using System.Linq;
using Common.Testing.IO;
using Common.Testing.Traits;
using Kable.ProtocolPack.Loading;
using Kable.ProtocolPack.Tests.Support;
using Shouldly;
using Xunit;

namespace Kable.ProtocolPack.Tests.Loading;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ProtocolPackLoaderTests
{
    [Fact]
    public void Load_MassHunter_HasAsciiLineAndThreeCommands()
    {
        var pack = ProtocolPackLoader.Load(PackTestFolder.MassHunter);

        pack.ProtocolPackVersion.ShouldBe(1);
        pack.Name.ShouldBe("MassHunter-7700");
        pack.Codec.ShouldBe("AsciiLine");
        pack.Endpoint?.Transport.ShouldBe("Tcp");
        pack.Endpoint?.Port.ShouldBe(9000);
        pack.Commands.Count.ShouldBe(3);
        pack.Maps.ShouldBeEmpty();

        pack.Commands.ShouldContain(c => c.Name == "IgnitePlasma" && c.Match == "oPON");
        pack.Commands.ShouldContain(c => c.Name == "QueryStatus" && c.Match == "qSTAT");
        pack.Commands.ShouldContain(c => c.Name == "Abort" && c.Match == "oABORT");

        var ignite = pack.Commands.Single(c => c.Name == "IgnitePlasma");
        ignite.Ok?.Replies.ShouldBe(new[] { "ACK" });
        ignite.Errors.Count.ShouldBe(2);
        ignite.Errors.ShouldContain(e => e.Name == "busy" && e.Replies.Contains("ERR:BUSY"));
        pack.Unmatched?.Replies.ShouldBe(new[] { "NAK" });
    }

    [Fact]
    public void Load_AbbTalys_HasModbusTcpAndThreeMapBlocks()
    {
        var pack = ProtocolPackLoader.Load(PackTestFolder.AbbTalys);

        pack.Name.ShouldBe("ABB-TALYS");
        pack.Codec.ShouldBe("ModbusTcp");
        pack.UnitId.ShouldBe((byte)1);
        pack.Commands.ShouldBeEmpty();
        pack.Maps.Count.ShouldBe(3);

        var status = pack.Maps.Single(m => m.Name == "StatusBlock");
        status.Table.ShouldBe("holding");
        status.Addr.ShouldBe(100);
        status.Values.Select(ToInt32).ToArray().ShouldBe(new[] { 1, 0, 42 });

        var spare = pack.Maps.Single(m => m.Name == "Spare");
        spare.Range?.Start.ShouldBe(200);
        spare.Range?.Count.ShouldBe(16);
        ToInt32(spare.Fill!).ShouldBe(0);

        var coils = pack.Maps.Single(m => m.Name == "Digitals");
        coils.Table.ShouldBe("coil");
        coils.Values.Cast<bool>().ToArray().ShouldBe(new[] { true, false, true });
    }

    [Fact]
    public void Load_LinePlc_HasMelsecAndTwoMaps()
    {
        var pack = ProtocolPackLoader.Load(PackTestFolder.LinePlc);

        pack.Name.ShouldBe("Line-PLC");
        pack.Codec.ShouldBe("MelsecSlmp3E");
        pack.Commands.ShouldBeEmpty();
        pack.Maps.Count.ShouldBe(2);

        var data = pack.Maps.Single(m => m.Name == "DataBlock");
        data.Code.ShouldBe("D");
        data.Addr.ShouldBe(1000);
        data.Points.ShouldBe(8);
        data.Values.Select(ToInt32).ToArray().ShouldBe(new[] { 0, 0 });

        var inputs = pack.Maps.Single(m => m.Name == "Inputs");
        inputs.Code.ShouldBe("X");
        inputs.Addr.ShouldBe(0);
        inputs.Points.ShouldBe(16);
    }

    [Fact]
    public void Load_MissingProtocolFile_ThrowsProtocolPackException()
    {
        using var scope = new TempDirectoryScope("kable-pp-missing");
        var ex = Should.Throw<ProtocolPackException>(() => ProtocolPackLoader.Load(scope.DirectoryPath));
        ex.Message.ShouldContain("protocol.kable.yaml", Case.Insensitive);
    }

    private static int ToInt32(object value) => Convert.ToInt32(value, CultureInfo.InvariantCulture);
}
