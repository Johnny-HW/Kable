using Common.Testing.Traits;
using Kable.ProtocolPack.Loading;
using Kable.ProtocolPack.Tests.Support;
using Shouldly;
using Xunit;

namespace Kable.ProtocolPack.Tests.Loading;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ProtocolPackValidatorTests
{
    [Theory]
    [InlineData("MassHunter-7700", "protocol.kable.yaml", false, "protocolPackVersion: 1", "protocolPackVersion: 2", "version", "2", true)]
    [InlineData("MassHunter-7700", "commands/oPON.kable.yaml", false, "name: IgnitePlasma", "name: IgnitePlasma\ncodec: AsciiLine", "codec", "command", true)]
    [InlineData("MassHunter-7700", "commands/dup.kable.yaml", true, "", "name: DuplicateIgnite\nmatch: oPON\nok:\n  replies:\n    - ACK\n", "duplicate", "oPON", false)]
    [InlineData("MassHunter-7700", "commands/oBATCH.kable.yaml", true, "", "name: StartBatch\nmatch: \"oBATCH.{BatchPath}\"\nok:\n  replies:\n    - ACK\n", "BatchPath", "params", true)]
    [InlineData("ABB-TALYS", "maps/scalar.kable.yaml", true, "", "name: ScalarBlock\ntable: holding\naddr: 10\nvalue: 1\n", "value", "scalar", true)]
    [InlineData("Line-PLC", "maps/D.kable.yaml", false, "code: D", "code: QQ", "QQ", "MelsecDeviceCode", false)]
    public void Load_InvalidPackMutation_ThrowsProtocolPackException(
        string fixture,
        string relativeFile,
        bool writeNewFile,
        string findText,
        string replacementOrContent,
        string expectedToken1,
        string expectedToken2,
        bool secondTokenInsensitive)
    {
        using var scope = PackTestFolder.CloneScoped(fixture);
        string normalizedRel = relativeFile.Replace('/', Path.DirectorySeparatorChar);
        if (writeNewFile)
        {
            PackTestFolder.WriteAllText(scope.Folder, normalizedRel, replacementOrContent);
        }
        else
        {
            PackTestFolder.ReplaceInFile(scope.Folder, normalizedRel, findText, replacementOrContent);
        }

        var ex = Should.Throw<ProtocolPackException>(() => ProtocolPackLoader.Load(scope.Folder));
        ex.Message.ShouldContain(expectedToken1, Case.Insensitive);
        ex.Message.ShouldContain(expectedToken2, secondTokenInsensitive ? Case.Insensitive : Case.Sensitive);
    }

    [Fact]
    public void Validate_ValidMassHunter_ReturnsNoErrors()
    {
        var pack = ProtocolPackLoader.Load(PackTestFolder.MassHunter);
        ProtocolPackValidator.Validate(pack).ShouldBeEmpty();
    }
}
