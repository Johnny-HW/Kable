namespace Kable.Generators.Tests.Binary;

using System;
using System.Linq;
using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class BinaryPacketVisibilityTests
{
    [Theory]
    [InlineData("BinaryConsumerTests", false)]
    [InlineData("ExternalBinaryConsumer", true)]
    public void ReferencedLib_InternalsVisibleToAndExternal_AvoidsCS0436(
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
        libDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();

        var libRef = MetadataReference.CreateFromImage(libBytes);
        var (asm, genDiags, emitDiags, runResult) = BinaryPacketGeneratorTestHost.Compile(
            [consumerSource],
            allowEmitFailure: false,
            assemblyName: consumerAssemblyName,
            libRef);

        genDiags.ShouldBeEmpty();
        emitDiags.Where(d => d.Id == "CS0436" || d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        bool emittedAttr = runResult.GeneratedTrees.Any(
            t => t.FilePath.EndsWith("BinaryPacketAttributes.g.cs", StringComparison.Ordinal));
        emittedAttr.ShouldBe(expectLocalAttributeEmission);
        runResult.GeneratedTrees.ShouldContain(
            t => t.FilePath.EndsWith("ConsumerHeader.BinaryPacket.g.cs", StringComparison.Ordinal));
        asm.ShouldNotBeNull();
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

        genDiags.ShouldBeEmpty();
        emitDiags.Where(d => d.Id == "CS0436" || d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        runResult.GeneratedTrees.Any(
            t => t.FilePath.EndsWith("BinaryPacketAttributes.g.cs", StringComparison.Ordinal)).ShouldBeFalse();
    }
}
