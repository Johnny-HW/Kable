namespace Kable.Generators.Tests.Gem;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Generators.Gem;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class GemHandlerGeneratorTestHost
{
    public const string GemRuntimeStubs = """
namespace Kable.Hsms.Secs2
{
    public sealed class SecsItem
    {
        public string Tag { get; }
        public SecsItem(string tag) => Tag = tag;
    }
}

namespace Kable.Hsms.Protocol
{
    using Kable.Hsms.Secs2;

    public sealed class HsmsMessage
    {
        public SecsItem? Body { get; }
        public HsmsMessage(SecsItem? body = null) => Body = body;
        public SecsItem? DecodeBody() => Body;
    }
}

namespace Kable.Gem.Routing
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Kable.Hsms.Protocol;
    using Kable.Hsms.Secs2;

    public sealed class GemStreamRouter
    {
        private readonly Dictionary<(byte Stream, byte Function), Func<HsmsMessage, CancellationToken, Task<SecsItem?>>> _routes = new();

        public void Register(byte stream, byte function, Func<HsmsMessage, CancellationToken, Task<SecsItem?>> handler)
            => _routes[(stream, function)] = handler;

        public void Register(byte stream, byte function, Func<HsmsMessage, SecsItem?> handler)
            => _routes[(stream, function)] = (msg, _) => Task.FromResult(handler(msg));

        public bool Contains(byte stream, byte function) => _routes.ContainsKey((stream, function));

        public Task<SecsItem?> InvokeAsync(byte stream, byte function, HsmsMessage msg, CancellationToken ct = default)
            => _routes[(stream, function)](msg, ct);
    }
}
""";

    public static (
        Assembly? Assembly,
        ImmutableArray<Diagnostic> GeneratorDiagnostics,
        ImmutableArray<Diagnostic> EmitDiagnostics,
        GeneratorDriverRunResult RunResult) Compile(
        string[] sources,
        bool includeGemStubs = true,
        bool allowEmitFailure = false,
        string? assemblyName = null,
        params MetadataReference[] extraReferences)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var trees = new List<SyntaxTree>();
        if (includeGemStubs)
        {
            trees.Add(CSharpSyntaxTree.ParseText(GemRuntimeStubs, parseOptions, path: "GemStubs.cs"));
        }

        for (int i = 0; i < sources.Length; i++)
        {
            trees.Add(CSharpSyntaxTree.ParseText(sources[i], parseOptions, path: $"UserSource_{i}.cs"));
        }

        var refs = CollectReferences().AddRange(extraReferences);
        var compilation = CSharpCompilation.Create(
            assemblyName ?? ("GemGenTest_" + Guid.NewGuid().ToString("N")),
            trees,
            refs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new GemHandlerSourceGenerator().AsSourceGenerator()],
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
        bool includeGemStubs = true,
        params MetadataReference[] extraReferences)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var trees = new List<SyntaxTree>();
        if (includeGemStubs)
        {
            trees.Add(CSharpSyntaxTree.ParseText(GemRuntimeStubs, parseOptions, path: "GemStubs.cs"));
        }

        for (int i = 0; i < sources.Length; i++)
        {
            trees.Add(CSharpSyntaxTree.ParseText(sources[i], parseOptions, path: $"Part_{i}.cs"));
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
            [new GemHandlerSourceGenerator().AsSourceGenerator()],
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
