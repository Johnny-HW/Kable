namespace Kable.Generators.Tests.Binary;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using Kable.Generators.Binary;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class BinaryPacketGeneratorTestHost
{
    public static (
        Assembly? Assembly,
        ImmutableArray<Diagnostic> GeneratorDiagnostics,
        ImmutableArray<Diagnostic> EmitDiagnostics,
        GeneratorDriverRunResult RunResult) Compile(
        string[] sources,
        bool allowEmitFailure = false,
        string? assemblyName = null,
        params MetadataReference[] extraReferences)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var trees = new SyntaxTree[sources.Length];
        for (int i = 0; i < sources.Length; i++)
        {
            trees[i] = CSharpSyntaxTree.ParseText(sources[i], parseOptions, path: $"UserSource_{i}.cs");
        }

        var refs = CollectReferences().AddRange(extraReferences);
        var compilation = CSharpCompilation.Create(
            assemblyName ?? ("BinaryGenTest_" + Guid.NewGuid().ToString("N")),
            trees,
            refs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new BinaryPacketSourceGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var genDiagnostics);
        var runResult = driver.GetRunResult();

        using var ms = new MemoryStream();
        var emitResult = outputCompilation.Emit(ms);
        if (!allowEmitFailure)
        {
            emitResult.Success.Should().BeTrue(
                string.Join(Environment.NewLine, emitResult.Diagnostics.Select(d => d.ToString())));
        }

        Assembly? asm = emitResult.Success ? Assembly.Load(ms.ToArray()) : null;
        return (asm, genDiagnostics, emitResult.Diagnostics, runResult);
    }

    public static (byte[] Image, ImmutableArray<Diagnostic> Diagnostics) EmitAssemblyBytes(
        string assemblyName,
        string[] sources,
        params MetadataReference[] extraReferences)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var trees = new SyntaxTree[sources.Length];
        for (int i = 0; i < sources.Length; i++)
        {
            trees[i] = CSharpSyntaxTree.ParseText(sources[i], parseOptions, path: $"LibPart_{i}.cs");
        }

        var refs = CollectReferences().AddRange(extraReferences);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            refs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new BinaryPacketSourceGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var genDiagnostics);

        using var ms = new MemoryStream();
        var emitResult = outputCompilation.Emit(ms);
        emitResult.Success.Should().BeTrue(
            string.Join(Environment.NewLine, emitResult.Diagnostics.Select(d => d.ToString())));
        return (ms.ToArray(), genDiagnostics.AddRange(emitResult.Diagnostics));
    }

    private static ImmutableArray<MetadataReference> CollectReferences()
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

        return builder.ToImmutable();
    }
}
