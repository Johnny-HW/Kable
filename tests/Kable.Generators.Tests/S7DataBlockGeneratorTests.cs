namespace Kable.Generators.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Common.Testing.Traits;
using Kable.Core.Plc;
using Kable.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;
using Xunit;

[S7DataBlock(15)]
public partial struct CompileTimeS7Block
{
    [S7Field(0, bitOffset: 0)]
    public bool Ready { get; set; }

    [S7Field(0, bitOffset: 3)]
    public bool Faulted { get; set; }

    [S7Field(2)]
    public short Setpoint { get; set; }

    [S7Field(4)]
    public float ActualValue { get; set; }
}

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class S7DataBlockGeneratorTests
{
    [Fact]
    public void CompileTimeGeneratedStruct_AllFields_RoundTripsThroughIS7StructCodec()
    {
        IS7StructCodec<CompileTimeS7Block> codec = CompileTimeS7Block.S7Codec;
        codec.DbNumber.ShouldBe((ushort)15);
        codec.ByteLength.ShouldBe(8);

        var input = new CompileTimeS7Block
        {
            Ready = true,
            Faulted = true,
            Setpoint = -321,
            ActualValue = 42.5f
        };

        byte[] buffer = new byte[codec.ByteLength];
        codec.WriteTo(input, buffer);

        buffer[0].ShouldBe((byte)0b0000_1001);
        BinaryPrimitives.ReadInt16BigEndian(buffer.AsSpan(2, 2)).ShouldBe((short)-321);
        BinaryPrimitives.ReadSingleBigEndian(buffer.AsSpan(4, 4)).ShouldBe(42.5f);

        CompileTimeS7Block decoded = codec.ReadFrom(buffer);
        decoded.Ready.ShouldBeTrue();
        decoded.Faulted.ShouldBeTrue();
        decoded.Setpoint.ShouldBe((short)-321);
        decoded.ActualValue.ShouldBe(42.5f);
    }

    [Fact]
    public void GeneratedStructAndClass_AllSupportedTypes_RoundTripAtRuntime()
    {
        string userSource = """
namespace TestPlcApp;

using System;
using Kable.Core.Plc;
using Kable.Generators;

[S7DataBlock(101, byteLength: 64)]
public partial struct FullTelemetryBlock
{
    [S7Field(0, bitOffset: 0)] public bool Bit0 { get; set; }
    [S7Field(0, bitOffset: 7)] public bool Bit7 { get; set; }
    [S7Field(1)] public byte StatusByte { get; set; }
    [S7Field(2)] public short Signed16 { get; set; }
    [S7Field(4)] public ushort Unsigned16 { get; set; }
    [S7Field(6)] public int Signed32 { get; set; }
    [S7Field(10)] public uint Unsigned32 { get; set; }
    [S7Field(14)] public float SingleVal { get; set; }
    [S7Field(18)] public double DoubleVal { get; set; }
    [S7Field(26, maxLength: 10)] public string TagName { get; set; }
    [S7Field(38)] public DateTime Timestamp { get; set; }
    [S7Field(46, maxLength: 6)] public byte[] RawBytes { get; set; }
}

[S7DataBlock(202)]
public partial class ClassRecipeBlock
{
    [S7Field(0)] public int RecipeId { get; set; }
    [S7Field(4, maxLength: 8)] public string Code { get; set; } = string.Empty;
}
""";

        var (assembly, diagnostics) = CompileWithGenerator(userSource);
        diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        Type structType = assembly.GetType("TestPlcApp.FullTelemetryBlock")!;
        var codecProp = structType.GetProperty("S7Codec", BindingFlags.Public | BindingFlags.Static)!;
        object codec = codecProp.GetValue(null)!;

        ((ushort)codec.GetType().GetProperty("DbNumber")!.GetValue(codec)!).ShouldBe((ushort)101);
        ((int)codec.GetType().GetProperty("ByteLength")!.GetValue(codec)!).ShouldBe(64);

        object instance = Activator.CreateInstance(structType)!;
        structType.GetProperty("Bit0")!.SetValue(instance, true);
        structType.GetProperty("Bit7")!.SetValue(instance, true);
        structType.GetProperty("StatusByte")!.SetValue(instance, (byte)0x5A);
        structType.GetProperty("Signed16")!.SetValue(instance, (short)-1234);
        structType.GetProperty("Unsigned16")!.SetValue(instance, (ushort)54321);
        structType.GetProperty("Signed32")!.SetValue(instance, -0x1234567);
        structType.GetProperty("Unsigned32")!.SetValue(instance, 0xCAFEBABEu);
        structType.GetProperty("SingleVal")!.SetValue(instance, 12.75f);
        structType.GetProperty("DoubleVal")!.SetValue(instance, 98765.4321d);
        structType.GetProperty("TagName")!.SetValue(instance, "LINE_01");
        var dt = new DateTime(2026, 8, 20, 11, 22, 33, 456);
        structType.GetProperty("Timestamp")!.SetValue(instance, dt);
        structType.GetProperty("RawBytes")!.SetValue(instance, new byte[] { 1, 2, 3, 4, 5, 6 });

        byte[] wire = new byte[64];
        InvokeWriteTo(structType, codec, instance, wire);
        wire[0].ShouldBe((byte)0b1000_0001);
        wire[1].ShouldBe((byte)0x5A);
        BinaryPrimitives.ReadInt16BigEndian(wire.AsSpan(2, 2)).ShouldBe((short)-1234);
        BinaryPrimitives.ReadDoubleBigEndian(wire.AsSpan(18, 8)).ShouldBe(98765.4321d);
        wire[26].ShouldBe((byte)10);
        wire[27].ShouldBe((byte)7);

        object roundTripped = InvokeReadFrom(structType, codec, wire);
        structType.GetProperty("Bit0")!.GetValue(roundTripped).ShouldBe(true);
        structType.GetProperty("Bit7")!.GetValue(roundTripped).ShouldBe(true);
        structType.GetProperty("StatusByte")!.GetValue(roundTripped).ShouldBe((byte)0x5A);
        structType.GetProperty("Signed16")!.GetValue(roundTripped).ShouldBe((short)-1234);
        structType.GetProperty("Unsigned16")!.GetValue(roundTripped).ShouldBe((ushort)54321);
        structType.GetProperty("Signed32")!.GetValue(roundTripped).ShouldBe(-0x1234567);
        structType.GetProperty("Unsigned32")!.GetValue(roundTripped).ShouldBe(0xCAFEBABEu);
        structType.GetProperty("SingleVal")!.GetValue(roundTripped).ShouldBe(12.75f);
        structType.GetProperty("DoubleVal")!.GetValue(roundTripped).ShouldBe(98765.4321d);
        structType.GetProperty("TagName")!.GetValue(roundTripped).ShouldBe("LINE_01");
        structType.GetProperty("Timestamp")!.GetValue(roundTripped).ShouldBe(dt);
        ((byte[])structType.GetProperty("RawBytes")!.GetValue(roundTripped)!).ShouldBe(new byte[] { 1, 2, 3, 4, 5, 6 });

        Type classType = assembly.GetType("TestPlcApp.ClassRecipeBlock")!;
        object classCodec = classType.GetProperty("S7Codec", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        ((ushort)classCodec.GetType().GetProperty("DbNumber")!.GetValue(classCodec)!).ShouldBe((ushort)202);
        ((int)classCodec.GetType().GetProperty("ByteLength")!.GetValue(classCodec)!).ShouldBe(14);
        object classVal = Activator.CreateInstance(classType)!;
        classType.GetProperty("RecipeId")!.SetValue(classVal, 777);
        classType.GetProperty("Code")!.SetValue(classVal, "RCP-9");
        byte[] classWire = new byte[14];
        InvokeWriteTo(classType, classCodec, classVal, classWire);
        object classDecoded = InvokeReadFrom(classType, classCodec, classWire);
        classType.GetProperty("RecipeId")!.GetValue(classDecoded).ShouldBe(777);
        classType.GetProperty("Code")!.GetValue(classDecoded).ShouldBe("RCP-9");
    }

    private static (Assembly Assembly, ImmutableArray<Diagnostic> Diagnostics) CompileWithGenerator(string userSource)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "S7GenCompile_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(userSource, parseOptions)],
            CollectReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ProtocolSourceGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
        using var stream = new MemoryStream();
        var emitResult = outputCompilation.Emit(stream);
        emitResult.Success.ShouldBeTrue(
            string.Join(Environment.NewLine, emitResult.Diagnostics.Select(d => d.ToString())));

        return (Assembly.Load(stream.ToArray()), diagnostics);
    }

    internal static ImmutableArray<MetadataReference> CollectReferences()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builder = ImmutableArray.CreateBuilder<MetadataReference>();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!asm.IsDynamic && !string.IsNullOrEmpty(asm.Location) && seen.Add(asm.Location))
            {
                builder.Add(MetadataReference.CreateFromFile(asm.Location));
            }
        }

        var coreAsm = typeof(IS7StructCodec<>).Assembly;
        if (!string.IsNullOrEmpty(coreAsm.Location) && seen.Add(coreAsm.Location))
        {
            builder.Add(MetadataReference.CreateFromFile(coreAsm.Location));
        }

        return builder.ToImmutable();
    }

    private static void InvokeWriteTo(Type targetType, object codec, object value, byte[] buffer)
    {
        typeof(S7DataBlockGeneratorTests)
            .GetMethod(nameof(InvokeWriteToCore), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(targetType)
            .Invoke(null, [codec, value, buffer]);
    }

    private static object InvokeReadFrom(Type targetType, object codec, byte[] buffer)
        => typeof(S7DataBlockGeneratorTests)
            .GetMethod(nameof(InvokeReadFromCore), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(targetType)
            .Invoke(null, [codec, buffer])!;

    private static void InvokeWriteToCore<T>(IS7StructCodec<T> codec, T value, byte[] buffer)
        => codec.WriteTo(value, buffer);

    private static T InvokeReadFromCore<T>(IS7StructCodec<T> codec, byte[] buffer)
        => codec.ReadFrom(buffer);
}
