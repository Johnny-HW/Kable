namespace Kable.Generators.Tests.Localization;

using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Common.Testing.Traits;
using Kable.Generators.Localization;
using Kable.Generators.Tests.ProtocolPack;
using Kable.Localization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class LocalizationGeneratorTests
{
    private const string LocalizerHostSource = """
namespace Kable.Localization;

using System;
using System.Collections.Generic;
using System.Globalization;

public enum KableErrorCode
{
    None = 0,
    DeviceDisconnected = 1001,
    DeviceTimeout = 1002,
    ProtocolViolation = 1003,
    InvalidCast = 1004,
    ConnectionFailed = 1005,
    OperationCanceled = 1006,
    BufferOverflow = 1007,
    HeartbeatLost = 1008,
    HardwareFault = 1009
}

public sealed partial class KableLocalizer
{
    private readonly Dictionary<string, Dictionary<KableErrorCode, string>> _errorDictionary = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string>> _stringDictionary = new(StringComparer.OrdinalIgnoreCase);

    public KableLocalizer() => InitializeDefaultTranslations();

    public string GetError(string culture, KableErrorCode code, params object[] args)
    {
        var template = _errorDictionary[culture][code];
        return args.Length > 0 ? string.Format(CultureInfo.InvariantCulture, template, args) : template;
    }

    public bool TryGetString(string culture, string key, out string? value)
    {
        value = null;
        return _stringDictionary.TryGetValue(culture, out var dict) && dict.TryGetValue(key, out value);
    }

    private partial void InitializeDefaultTranslations();
}
""";

    [Theory]
    [InlineData("en", "Success.", "Command 'READ' timed out after 3000ms.", "💬 Aperiodic Commands", true)]
    [InlineData("ko", "성공.", "명령어 'READ'이(가) 3000ms 동안 응답이 없어 시간 초과되었습니다.", "💬 수시 명령 통신 (Aperiodic)", true)]
    [InlineData("zh-CN", "成功。", "命令 'READ' 在 3000ms 后响应超时。", "💬 非周期性命令 (Aperiodic)", true)]
    [InlineData("zh-TW", "成功。", "指令 'READ' 在 3000ms 後回應逾時。", "💬 非週期性指令 (Aperiodic)", true)]
    [InlineData("ja", "成功。", "コマンド 'READ' の応答が 3000ms 待機後にタイムアウトしました。", "💬 随時コマンド通信 (Aperiodic)", true)]
    [InlineData("de", "Erfolgreich.", "Befehl 'READ' hat nach 3000ms eine Zeitüberschreitung verursacht.", "💬 Aperiodische Befehle", true)]
    [InlineData("fr", "Succès.", "La commande 'READ' a expiré après 3000ms.", null, false)]
    [InlineData("es", "Éxito.", "El comando 'READ' agotó el tiempo de espera tras 3000ms.", "💬 Comandos Aperiódicos", true)]
    public void KableTranslationsYaml_AllCultures_GeneratesExactTranslations(
        string cultureKey,
        string expectedNone,
        string expectedTimeout,
        string? expectedConsoleHeader,
        bool hasStringDictionary)
    {
        string yamlPath = LocateKableTranslationsYaml();
        string yaml = File.ReadAllText(yamlPath);

        var (assembly, diagnostics, generatedSource) = CompileWithLocalizationGenerator(
            LocalizerHostSource,
            new InMemoryAdditionalText(yamlPath, yaml));

        diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        generatedSource.ShouldNotBeNull();
        generatedSource.ShouldNotContain("FrozenDictionary");
        generatedSource.ShouldContain("StringComparer.OrdinalIgnoreCase");

        Type localizerType = assembly.GetType("Kable.Localization.KableLocalizer")!;
        object instance = Activator.CreateInstance(localizerType)!;

        string noneMsg = (string)localizerType.GetMethod("GetError")!
            .Invoke(instance, [cultureKey, Enum.ToObject(assembly.GetType("Kable.Localization.KableErrorCode")!, 0), Array.Empty<object>()])!;
        noneMsg.ShouldBe(expectedNone);

        string timeoutMsg = (string)localizerType.GetMethod("GetError")!
            .Invoke(instance, [cultureKey, Enum.ToObject(assembly.GetType("Kable.Localization.KableErrorCode")!, 1002), new object[] { "READ", 3000 }])!;
        timeoutMsg.ShouldBe(expectedTimeout);

        object?[] args = [cultureKey, "Header_CommandConsole", null];
        bool foundString = (bool)localizerType.GetMethod("TryGetString")!.Invoke(instance, args)!;
        foundString.ShouldBe(hasStringDictionary);
        if (hasStringDictionary)
        {
            args[2].ShouldBe(expectedConsoleHeader);
        }
    }

    [Theory]
    [InlineData("en-US", "Success.", "💬 Aperiodic Commands")]
    [InlineData("ko-KR", "성공.", "💬 수시 명령 통신 (Aperiodic)")]
    [InlineData("zh-CN", "成功。", "💬 非周期性命令 (Aperiodic)")]
    [InlineData("zh-TW", "成功。", "💬 非週期性指令 (Aperiodic)")]
    [InlineData("ja-JP", "成功。", "💬 随時コマンド通信 (Aperiodic)")]
    [InlineData("de-DE", "Erfolgreich.", "💬 Aperiodische Befehle")]
    [InlineData("fr-FR", "Succès.", "💬 Aperiodic Commands")]
    [InlineData("es-ES", "Éxito.", "💬 Comandos Aperiódicos")]
    public void CompiledKableCoreLocalizer_CultureSet_MatchesGeneratedYaml(
        string cultureName,
        string expectedNone,
        string expectedHeader)
    {
        var localizer = new KableLocalizer();
        localizer.SetCulture(CultureInfo.GetCultureInfo(cultureName));

        localizer.GetErrorMessage(KableErrorCode.None).ShouldBe(expectedNone);
        localizer.GetString("Header_CommandConsole").ShouldBe(expectedHeader);
    }

    [Theory]
    [InlineData("languages: [broken", "KABLELOC001")]
    [InlineData("", "KABLELOC002")]
    [InlineData("other: {}", "KABLELOC002")]
    [InlineData("languages:\n  en:\n    errors:\n      UnknownCode: \"hi\"", "KABLELOC002")]
    [InlineData("languages:\n  en:\n    strings:\n      Key1:\n        nested: 1", "KABLELOC002")]
    [InlineData("languages:\n  en:\n    strings:\n      DupKey: \"a\"\n      dupkey: \"b\"", "KABLELOC002")]
    public void InvalidTranslationYaml_GeneratorRun_ReportsExpectedDiagnostic(string yaml, string expectedDiagnosticId)
    {
        var (_, diagnostics, _) = CompileWithLocalizationGenerator(
            LocalizerHostSource,
            new InMemoryAdditionalText("bad.translations.yaml", yaml),
            requireEmitSuccess: false);

        diagnostics.ShouldContain(d => d.Id == expectedDiagnosticId && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void NonTranslationAdditionalFiles_GeneratorRun_ProduceNoGeneratedOutput()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "EmptyLocTest",
            [CSharpSyntaxTree.ParseText("namespace EmptyApp { public static class Marker { } }", parseOptions)],
            CollectReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText("readme.yaml", "hello: world")],
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        diagnostics.ShouldBeEmpty();
        driver.GetRunResult().GeneratedTrees.ShouldBeEmpty();
    }

    private static string LocateKableTranslationsYaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "Kable.Core", "Localization", "kable.translations.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate src/Kable.Core/Localization/kable.translations.yaml.");
    }

    private static (Assembly Assembly, ImmutableArray<Diagnostic> Diagnostics, string? GeneratedSource) CompileWithLocalizationGenerator(
        string source,
        AdditionalText additionalText,
        bool requireEmitSuccess = true)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "LocGenTest_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            CollectReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts: [additionalText],
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
        var runResult = driver.GetRunResult();
        string? generated = runResult.GeneratedTrees.Select(static t => t.ToString()).FirstOrDefault();

        if (!requireEmitSuccess)
        {
            return (typeof(LocalizationGeneratorTests).Assembly, diagnostics, generated);
        }

        using var ms = new MemoryStream();
        var emitResult = outputCompilation.Emit(ms);
        emitResult.Success.ShouldBeTrue(string.Join(Environment.NewLine, emitResult.Diagnostics.Select(d => d.ToString())));
        return (Assembly.Load(ms.ToArray()), diagnostics, generated);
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
