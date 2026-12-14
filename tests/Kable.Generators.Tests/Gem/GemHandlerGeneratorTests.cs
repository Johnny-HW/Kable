namespace Kable.Generators.Tests.Gem;

using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Microsoft.CodeAnalysis;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemHandlerGeneratorTests
{
    private const string AllSignaturesConsumer = """
namespace TestGemApp
{
    using System.Threading;
    using System.Threading.Tasks;
    using Kable.Gem.Routing;
    using Kable.Hsms.Protocol;
    using Kable.Hsms.Secs2;

    public sealed partial class SampleGemEngine
    {
        public bool EnableOptional { get; set; }

        public void RegisterAll(GemStreamRouter router) => RegisterGeneratedHandlers(router);

        [GemHandler(1, 1)]
        private SecsItem? HandleS1F1() => new SecsItem("S1F1");

        [GemHandler(1, 13)]
        private SecsItem HandleS1F13(SecsItem? body) => new SecsItem("S1F13:" + (body?.Tag ?? "null"));

        [GemHandler(1, 15)]
        private SecsItem? HandleS1F15(HsmsMessage msg) => new SecsItem("S1F15:" + (msg.DecodeBody()?.Tag ?? "null"));

        [GemHandler(2, 41)]
        private Task<SecsItem?> HandleS2F41Async(HsmsMessage msg, CancellationToken ct)
            => Task.FromResult<SecsItem?>(new SecsItem("S2F41:" + (msg.DecodeBody()?.Tag ?? "null")));

        [GemHandler(2, 49, GuardProperty = nameof(EnableOptional))]
        private Task<SecsItem> HandleS2F49Async(SecsItem? body, CancellationToken ct)
            => Task.FromResult(new SecsItem("S2F49:" + (body?.Tag ?? "null")));

        [GemHandler(7, 1)]
        [GemHandler(7, 3)]
        private Task<SecsItem?> HandleRecipeAsync(HsmsMessage msg, CancellationToken ct)
            => Task.FromResult<SecsItem?>(new SecsItem("S7Fx:" + (msg.DecodeBody()?.Tag ?? "null")));
    }
}
""";

    [Theory]
    [InlineData(1, 1, null, "S1F1")]
    [InlineData(1, 13, "REQ13", "S1F13:REQ13")]
    [InlineData(1, 15, "REQ15", "S1F15:REQ15")]
    [InlineData(2, 41, "REQ41", "S2F41:REQ41")]
    [InlineData(7, 1, "RCP1", "S7Fx:RCP1")]
    [InlineData(7, 3, "RCP3", "S7Fx:RCP3")]
    public async Task AllSupportedSignatures_GeneratedRouter_RegistersAndDispatchesCorrectly(
        byte stream,
        byte function,
        string? bodyTag,
        string expectedTag)
    {
        var (assembly, genDiags, emitDiags, runResult) = GemHandlerGeneratorTestHost.Compile([AllSignaturesConsumer]);
        genDiags.ShouldBeEmpty();
        emitDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        string generatedHandlers = runResult.GeneratedTrees
            .Select(static t => t.ToString())
            .First(static s => s.Contains("RegisterGeneratedHandlers"));
        generatedHandlers.ShouldContain("ConfigureAwait(false)");

        Type routerType = assembly!.GetType("Kable.Gem.Routing.GemStreamRouter")!;
        Type engineType = assembly.GetType("TestGemApp.SampleGemEngine")!;
        Type msgType = assembly.GetType("Kable.Hsms.Protocol.HsmsMessage")!;
        Type itemType = assembly.GetType("Kable.Hsms.Secs2.SecsItem")!;

        object router = Activator.CreateInstance(routerType)!;
        object engine = Activator.CreateInstance(engineType)!;
        engineType.GetMethod("RegisterAll")!.Invoke(engine, [router]);

        object? body = bodyTag is null ? null : Activator.CreateInstance(itemType, bodyTag);
        object msg = Activator.CreateInstance(msgType, body)!;

        var task = (Task)routerType.GetMethod("InvokeAsync")!.Invoke(router, [stream, function, msg, CancellationToken.None])!;
        await task;
        object? reply = task.GetType().GetProperty("Result")!.GetValue(task);
        reply.ShouldNotBeNull();
        itemType.GetProperty("Tag")!.GetValue(reply).ShouldBe(expectedTag);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuardProperty_BooleanFlag_ConditionallyRegistersHandler(bool enableOptional)
    {
        var (assembly, genDiags, _, _) = GemHandlerGeneratorTestHost.Compile([AllSignaturesConsumer]);
        genDiags.ShouldBeEmpty();

        Type routerType = assembly!.GetType("Kable.Gem.Routing.GemStreamRouter")!;
        Type engineType = assembly.GetType("TestGemApp.SampleGemEngine")!;
        Type msgType = assembly.GetType("Kable.Hsms.Protocol.HsmsMessage")!;
        Type itemType = assembly.GetType("Kable.Hsms.Secs2.SecsItem")!;

        object router = Activator.CreateInstance(routerType)!;
        object engine = Activator.CreateInstance(engineType)!;
        engineType.GetProperty("EnableOptional")!.SetValue(engine, enableOptional);
        engineType.GetMethod("RegisterAll")!.Invoke(engine, [router]);

        bool contains = (bool)routerType.GetMethod("Contains")!.Invoke(router, [(byte)2, (byte)49])!;
        contains.ShouldBe(enableOptional);

        if (enableOptional)
        {
            object body = Activator.CreateInstance(itemType, "ENH")!;
            object msg = Activator.CreateInstance(msgType, body)!;
            var task = (Task)routerType.GetMethod("InvokeAsync")!.Invoke(router, [(byte)2, (byte)49, msg, CancellationToken.None])!;
            await task;
            object? reply = task.GetType().GetProperty("Result")!.GetValue(task);
            itemType.GetProperty("Tag")!.GetValue(reply).ShouldBe("S2F49:ENH");
        }
    }

    [Fact]
    public void NonGemAssemblyWithoutGemStreamRouter_GeneratorRun_DoesNotEmitGemHandlerAttribute()
    {
        var (_, genDiags, emitDiags, runResult) = GemHandlerGeneratorTestHost.Compile(
            ["namespace PlainApp { public sealed class PlainService { } }"],
            includeGemStubs: false);

        genDiags.ShouldBeEmpty();
        emitDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        runResult.GeneratedTrees.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("GemConsumerTests", false)]
    [InlineData("ExternalGemConsumer", true)]
    public void ReferencedGemLib_InternalsVisibleToAndExternal_AvoidsAttributeConflicts(
        string consumerAssemblyName,
        bool expectLocalAttributeEmission)
    {
        const string libSource = """
using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("GemConsumerTests")]

namespace Kable.Gem
{
    using Kable.Gem.Routing;
    using Kable.Hsms.Secs2;

    public sealed partial class LibEngine
    {
        [GemHandler(1, 1)]
        private SecsItem? HandleS1F1() => new SecsItem("LIB");
    }
}
""";
        const string consumerSource = """
namespace ConsumerNs
{
    using Kable.Gem.Routing;
    using Kable.Hsms.Secs2;

    public sealed partial class TestEngine
    {
        public void Init(GemStreamRouter router) => RegisterGeneratedHandlers(router);

        [GemHandler(1, 15)]
        private SecsItem? HandleS1F15() => new SecsItem("TEST");
    }
}
""";

        var (libBytes, libDiags) = GemHandlerGeneratorTestHost.EmitAssemblyBytes("GemLib", [libSource], includeGemStubs: true);
        libDiags.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();

        var libRef = MetadataReference.CreateFromImage(libBytes);
        var (_, genDiags, emitDiags, runResult) = GemHandlerGeneratorTestHost.Compile(
            [consumerSource],
            includeGemStubs: false,
            allowEmitFailure: false,
            assemblyName: consumerAssemblyName,
            libRef);

        genDiags.ShouldBeEmpty();
        emitDiags.Where(d => d.Id == "CS0436" || d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        bool emittedAttr = runResult.GeneratedTrees.Any(t => t.FilePath.EndsWith("GemHandlerAttribute.g.cs", StringComparison.Ordinal));
        emittedAttr.ShouldBe(expectLocalAttributeEmission);
        runResult.GeneratedTrees.ShouldContain(t => t.FilePath.EndsWith("GemHandlers.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void MultiplePartialFiles_SameEngineType_MergeIntoSingleRegisterGeneratedHandlers()
    {
        const string partA = """
namespace SplitApp;
using Kable.Gem.Routing;
using Kable.Hsms.Secs2;

public sealed partial class SplitEngine
{
    public void Init(GemStreamRouter router) => RegisterGeneratedHandlers(router);

    [GemHandler(1, 1)]
    private SecsItem? HandleA() => new SecsItem("A");
}
""";
        const string partB = """
namespace SplitApp;
using Kable.Gem.Routing;
using Kable.Hsms.Secs2;

public sealed partial class SplitEngine
{
    [GemHandler(1, 15)]
    private SecsItem? HandleB() => new SecsItem("B");
}
""";

        var (assembly, genDiags, _, _) = GemHandlerGeneratorTestHost.Compile([partA, partB]);
        genDiags.ShouldBeEmpty();

        Type routerType = assembly!.GetType("Kable.Gem.Routing.GemStreamRouter")!;
        Type engineType = assembly.GetType("SplitApp.SplitEngine")!;
        object router = Activator.CreateInstance(routerType)!;
        object engine = Activator.CreateInstance(engineType)!;
        engineType.GetMethod("Init")!.Invoke(engine, [router]);

        ((bool)routerType.GetMethod("Contains")!.Invoke(router, [(byte)1, (byte)1])!).ShouldBeTrue();
        ((bool)routerType.GetMethod("Contains")!.Invoke(router, [(byte)1, (byte)15])!).ShouldBeTrue();
    }

    [Theory]
    [InlineData("public sealed class NonPartialEngine { [GemHandler(1, 1)] private SecsItem? M() => null; }", "KABLEGEM001")]
    [InlineData("public static partial class StaticEngine { [GemHandler(1, 1)] private static SecsItem? M() => null; }", "KABLEGEM001")]
    [InlineData("public sealed partial class BadSig { [GemHandler(1, 1)] private void M() { } }", "KABLEGEM002")]
    [InlineData("public sealed partial class BadSig { [GemHandler(1, 1)] private SecsItem? M(int x) => null; }", "KABLEGEM002")]
    [InlineData("public sealed partial class BadSig { [GemHandler(1, 1)] private SecsItem? M(SecsItem body) => null; }", "KABLEGEM002")]
    [InlineData("public sealed partial class BadSig { [GemHandler(1, 1)] private Task<SecsItem?> M() => Task.FromResult<SecsItem?>(null); }", "KABLEGEM002")]
    [InlineData("public sealed partial class BadSig { [GemHandler(1, 1)] private SecsItem? M<T>() => null; }", "KABLEGEM002")]
    [InlineData("public sealed partial class BadArgs { [GemHandler(300, 1)] private SecsItem? M() => null; }", "KABLEGEM002")]
    [InlineData(
        "public sealed partial class DupRoutes { [GemHandler(1, 1)] private SecsItem? A() => null; [GemHandler(1, 1)] private SecsItem? B() => null; }",
        "KABLEGEM003")]
    [InlineData(
        "public sealed partial class BadGuard { [GemHandler(1, 1, GuardProperty = \"MissingProp\")] private SecsItem? M() => null; }",
        "KABLEGEM004")]
    [InlineData(
        "public sealed partial class NonBoolGuard { public int Flag => 1; [GemHandler(1, 1, GuardProperty = nameof(Flag))] private SecsItem? M() => null; }",
        "KABLEGEM004")]
    public void InvalidUsage_GeneratorCompilation_ReportsExpectedDiagnostic(string classDeclaration, string expectedDiagnosticId)
    {
        string source = $$"""
namespace DiagGemApp
{
    using System.Threading;
    using System.Threading.Tasks;
    using Kable.Gem.Routing;
    using Kable.Hsms.Protocol;
    using Kable.Hsms.Secs2;

    {{classDeclaration}}
}
""";

        var (_, genDiags, _, _) = GemHandlerGeneratorTestHost.Compile([source], allowEmitFailure: true);
        genDiags.ShouldContain(d => d.Id == expectedDiagnosticId && d.Severity == DiagnosticSeverity.Error);
    }
}
