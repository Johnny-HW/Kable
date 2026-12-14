namespace Kable.Generators.Tests.Binary;

using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class BinaryPacketDiagnosticsTests
{
    [Theory]
    [InlineData("[BinaryPacket] public struct NonPartial { [WireField(0)] public byte A { get; set; } }", "KABLEBIN001")]
    [InlineData("public class NonPartialOuter { [BinaryPacket] public partial struct Inner { [WireField(0)] public byte A { get; set; } } }", "KABLEBIN001")]
    [InlineData("[BinaryPacket] public partial class ClassNotStruct { [WireField(0)] public byte A { get; set; } }", "KABLEBIN001")]
    [InlineData("[BinaryPacket] public partial struct NegativeOffset { [WireField(-1)] public byte A { get; set; } }", "KABLEBIN002")]
    [InlineData(
        "[BinaryPacket] public partial struct OverlapFields { [WireField(0)] public ushort A { get; set; } [WireField(1)] public ushort B { get; set; } }",
        "KABLEBIN002")]
    [InlineData(
        "[BinaryPacket] public partial struct ExactBoundaryOverlap { [WireField(0)] public uint A { get; set; } [WireField(3)] public byte B { get; set; } }",
        "KABLEBIN002")]
    [InlineData("[BinaryPacket] public partial struct UnsupportedFloat { [WireField(0)] public float A { get; set; } }", "KABLEBIN003")]
    [InlineData("[BinaryPacket] public partial struct UnsupportedDouble { [WireField(0)] public double A { get; set; } }", "KABLEBIN003")]
    [InlineData("[BinaryPacket] public partial struct UnsupportedBool { [WireField(0)] public bool A { get; set; } }", "KABLEBIN003")]
    [InlineData("[BinaryPacket] public partial struct UnsupportedString { [WireField(0)] public string A { get; set; } }", "KABLEBIN003")]
    [InlineData("[BinaryPacket] public partial struct UnsupportedDecimal { [WireField(0)] public decimal A { get; set; } }", "KABLEBIN003")]
    [InlineData("[BinaryPacket(3)] public partial struct SizeTooSmall { [WireField(0)] public uint A { get; set; } }", "KABLEBIN004")]
    [InlineData("[BinaryPacket(Size = 1)] public partial struct NamedSizeTooSmall { [WireField(0)] public ushort A { get; set; } }", "KABLEBIN004")]
    [InlineData("[BinaryPacket(-2)] public partial struct NegativeSize { [WireField(0)] public byte A { get; set; } }", "KABLEBIN004")]
    [InlineData("[BinaryPacket] public partial struct ReadOnlyNoCtor { [WireField(0)] public ushort A { get; } }", "KABLEBIN005")]
    [InlineData("[BinaryPacket] public partial struct StaticWireField { [WireField(0)] public static ushort A { get; set; } }", "KABLEBIN005")]
    public void InvalidDeclaration_GeneratorCompilation_ReportsExpectedDiagnostic(string typeDeclaration, string expectedDiagnosticId)
    {
        string source = $$"""
namespace DiagBinaryApp
{
    using Kable.Generators;

    {{typeDeclaration}}
}
""";

        var (_, genDiags, _, _) = BinaryPacketGeneratorTestHost.Compile([source], allowEmitFailure: true);
        genDiags.ShouldContain(d => d.Id == expectedDiagnosticId && d.Severity == DiagnosticSeverity.Error);
    }
}
