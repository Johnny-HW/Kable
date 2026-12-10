namespace Kable.Generators.Tests.Binary;

using System;
using System.Linq;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

public sealed class BinaryPacketVisibilityTests
{
    [Theory]
    [InlineData("BinaryConsumerTests", false)]
    [InlineData("ExternalBinaryConsumer", true)]
    public void ReferencedLib_HandlesInternalsVisibleToAndExternalConsumersWithoutCS0436(
        string consumerAssemblyName,
        bool expectLocalAttributeEmission)
    {
        const string libSource = """
using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("BinaryConsumerTests")]

namespace LibPackets
{
    using Kable.Generators;

    [BinaryPacket]
    public readonly partial struct LibHeader
    {
        [WireField(0)] public ushort Magic { get; init; }
        [WireField(2, WireEndianness.Little)] public byte Version { get; init; }
    }
}
""";
        const string consumerSource = """
namespace ConsumerPackets
{
    using Kable.Generators;

    [BinaryPacket]
    public readonly partial struct ConsumerHeader
    {
        [WireField(0, WireEndianness.Little)] public uint Id { get; init; }
        [WireField(4)] public ushort Flags { get; init; }
    }
}
""";

        var (libBytes, libDiags) = BinaryPacketGeneratorTestHost.EmitAssemblyBytes("BinaryLib", [libSource]);
        libDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning).Should().BeEmpty();

        var libRef = MetadataReference.CreateFromImage(libBytes);
        var (asm, genDiags, emitDiags, runResult) = BinaryPacketGeneratorTestHost.Compile(
            [consumerSource],
            allowEmitFailure: false,
            assemblyName: consumerAssemblyName,
            libRef);

        genDiags.Should().BeEmpty();
        emitDiags.Where(d => d.Id == "CS0436" || d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();

        bool emittedAttr = runResult.GeneratedTrees.Any(
            t => t.FilePath.EndsWith("BinaryPacketAttributes.g.cs", StringComparison.Ordinal));
        emittedAttr.Should().Be(expectLocalAttributeEmission);
        runResult.GeneratedTrees.Should().Contain(
            t => t.FilePath.EndsWith("ConsumerHeader.BinaryPacket.g.cs", StringComparison.Ordinal));
        asm.Should().NotBeNull();
    }

    [Fact]
    public void MultipleReferencedLibs_OneWithInternalsVisibleTo_EmitsZeroCS0436()
    {
        const string libASource = """
using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("MultiConsumerTests")]
namespace LibA { using Kable.Generators; [BinaryPacket] public partial struct PktA { [WireField(0)] public byte A { get; set; } } }
""";
        const string libBSource = """
namespace LibB { using Kable.Generators; [BinaryPacket] public partial struct PktB { [WireField(0)] public byte B { get; set; } } }
""";
        const string consumerSource = """
namespace MultiConsumer { using Kable.Generators; [BinaryPacket] public partial struct PktC { [WireField(0)] public ushort C { get; set; } } }
""";

        var (libABytes, _) = BinaryPacketGeneratorTestHost.EmitAssemblyBytes("BinLibA", [libASource]);
        var (libBBytes, _) = BinaryPacketGeneratorTestHost.EmitAssemblyBytes("BinLibB", [libBSource]);

        var (_, genDiags, emitDiags, runResult) = BinaryPacketGeneratorTestHost.Compile(
            [consumerSource],
            allowEmitFailure: false,
            assemblyName: "MultiConsumerTests",
            MetadataReference.CreateFromImage(libABytes),
            MetadataReference.CreateFromImage(libBBytes));

        genDiags.Should().BeEmpty();
        emitDiags.Where(d => d.Id == "CS0436" || d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        runResult.GeneratedTrees.Any(
            t => t.FilePath.EndsWith("BinaryPacketAttributes.g.cs", StringComparison.Ordinal)).Should().BeFalse();
    }
}
