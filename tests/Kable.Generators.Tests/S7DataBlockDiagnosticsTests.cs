namespace Kable.Generators.Tests;

using System;
using System.Collections.Immutable;
using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class S7DataBlockDiagnosticsTests
{
    [Fact]
    public void NonPartialType_S7DataBlock_ReportsKABLES7001()
    {
        string src = """
namespace TestErrors;
using Kable.Generators;

[S7DataBlock(10)]
public struct NonPartialBlock
{
    [S7Field(0)] public int Value { get; set; }
}
""";
        RunGeneratorOnly(src).ShouldContain(d => d.Id == "KABLES7001");
    }

    [Fact]
    public void OverlappingOrInvalidOffsets_S7DataBlock_ReportKABLES7002()
    {
        string overlapSrc = """
namespace TestErrors;
using Kable.Generators;

[S7DataBlock(10)]
public partial struct OverlappingBlock
{
    [S7Field(0)] public short First { get; set; }
    [S7Field(1)] public byte Second { get; set; }
}
""";
        RunGeneratorOnly(overlapSrc).ShouldContain(d => d.Id == "KABLES7002");

        string sameBitSrc = """
namespace TestErrors;
using Kable.Generators;

[S7DataBlock(10)]
public partial struct SameBitBlock
{
    [S7Field(0, 2)] public bool FlagA { get; set; }
    [S7Field(0, 2)] public bool FlagB { get; set; }
}
""";
        RunGeneratorOnly(sameBitSrc).ShouldContain(d => d.Id == "KABLES7002");

        string missingMaxLenSrc = """
namespace TestErrors;
using Kable.Generators;

[S7DataBlock(10)]
public partial struct MissingLenBlock
{
    [S7Field(0)] public string Name { get; set; }
}
""";
        RunGeneratorOnly(missingMaxLenSrc).ShouldContain(d => d.Id == "KABLES7002");

        string exceedByteLengthSrc = """
namespace TestErrors;
using Kable.Generators;

[S7DataBlock(10, byteLength: 2)]
public partial struct ExceedByteLengthBlock
{
    [S7Field(0)] public int Value { get; set; }
}
""";
        RunGeneratorOnly(exceedByteLengthSrc).ShouldContain(d => d.Id == "KABLES7002");
    }

    [Fact]
    public void UnsupportedFieldType_S7DataBlock_ReportsKABLES7003()
    {
        string src = """
namespace TestErrors;
using Kable.Generators;

[S7DataBlock(10)]
public partial struct UnsupportedFieldBlock
{
    [S7Field(0)] public decimal Price { get; set; }
}
""";
        RunGeneratorOnly(src).ShouldContain(d => d.Id == "KABLES7003");
    }

    private static ImmutableArray<Diagnostic> RunGeneratorOnly(string userSource)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "S7GenDiagTest_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(userSource, parseOptions)],
            S7DataBlockGeneratorTests.CollectReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ProtocolSourceGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        return diagnostics;
    }
}
