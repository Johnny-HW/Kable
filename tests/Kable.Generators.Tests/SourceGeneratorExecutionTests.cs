namespace Kable.Generators.Tests;

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using Common.Testing.Traits;
using Kable.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;
using Xunit;

[DeviceCommand("oPON")]
public readonly partial record struct TestIgniteCommand;

[DeviceCommand("oBATCH.{ScriptPath}")]
public readonly partial record struct TestBatchCommand(string ScriptPath);

[DeviceCommand("oAPPEND{SampleIndex}")]
public readonly partial record struct TestAppendCommand(int SampleIndex);

[DeviceCommand("oRESUME", IsUrgent = true)]
public readonly partial record struct TestEmergencyCommand;

[DeviceCommand("oVALVE.{ValveId}:{State}")]
public readonly partial record struct TestValveCommand(string ValveId, int State);

[Trait(TestCategories.Category, TestCategories.Unit)]
public class SourceGeneratorExecutionTests
{
    [Fact]
    public void GeneratedCommand_StaticWireTemplate_FormatsCorrectly()
    {
        var cmd = new TestIgniteCommand();
        cmd.FormatWireMessage().ShouldBe("oPON");
        cmd.IsUrgent.ShouldBeFalse();
        IDeviceWireCommand iface = cmd;
        iface.ShouldNotBeNull();
    }

    [Fact]
    public void GeneratedCommand_WithParameters_InterpolatesCorrectly()
    {
        var batchCmd = new TestBatchCommand(@"C:\scripts\batch.script");
        batchCmd.FormatWireMessage().ShouldBe(@"oBATCH.C:\scripts\batch.script");

        var appendCmd = new TestAppendCommand(10);
        appendCmd.FormatWireMessage().ShouldBe("oAPPEND10");
    }

    [Fact]
    public void GeneratedCommand_UrgentMarker_SetsIsUrgentTrue()
    {
        var emergencyCmd = new TestEmergencyCommand();
        emergencyCmd.FormatWireMessage().ShouldBe("oRESUME");
        emergencyCmd.IsUrgent.ShouldBeTrue();
    }

    [Fact]
    public void TC_GEN_102_Generator_MultiParamRecords_InterpolatesAllParametersCorrectly()
    {
        var cmd = new TestValveCommand("V12", 1);
        cmd.FormatWireMessage().ShouldBe("oVALVE.V12:1");
        cmd.IsUrgent.ShouldBeFalse();
    }

    [Theory]
    [InlineData(
        "TestCompilation",
        "namespace TestApp;\nusing Kable.Generators;\n[DeviceCommand(\"SAMPLE.{Id}:{Volume}\")]\npublic readonly partial record struct MeasureSampleCommand(string Id, double Volume);",
        "MeasureSampleCommand",
        "$\"SAMPLE.{Id}:{Volume}\"",
        true)]
    [InlineData(
        "TestCompilationEscaped",
        "namespace TestApp;\nusing Kable.Generators;\n[DeviceCommand(\"SET_CONFIG:{{{Key}:{Value}}}\")]\npublic readonly partial record struct ConfigCommand(string Key, string Value);",
        "ConfigCommand",
        "$\"SET_CONFIG:{{{Key}:{Value}}}\"",
        false)]
    [InlineData(
        "TestCompilationSpecialNs",
        "namespace Special_App.Sub_Module.V1_0;\nusing Kable.Generators;\n[DeviceCommand(\"CMD_SPECIAL\")]\npublic readonly partial record struct SpecialNamespaceCommand;",
        "SpecialNamespaceCommand",
        "namespace Special_App.Sub_Module.V1_0",
        false)]
    [InlineData(
        "TestCompilationClass",
        "namespace TestApp;\nusing Kable.Generators;\n[DeviceCommand(\"RESET_CONTROLLER\")]\npublic partial class ResetControllerClassCommand;",
        "ResetControllerClassCommand",
        "partial class ResetControllerClassCommand : global::Kable.Generators.IDeviceWireCommand",
        false)]
    public void Generator_DriverExecution_GeneratesExpectedCodeSnippet(
        string compilationName,
        string userSource,
        string expectedTypeToken,
        string expectedSnippet,
        bool assertTreeCount)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(userSource);
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location)
        };

        var compilation = CSharpCompilation.Create(compilationName,
            new[] { syntaxTree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var generator = new ProtocolSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var runResult = driver.GetRunResult();
        if (assertTreeCount)
        {
            diagnostics.ShouldBeEmpty();
            runResult.GeneratedTrees.Length.ShouldBeGreaterThanOrEqualTo(2);
        }

        var generatedCode = runResult.GeneratedTrees
            .Select(t => t.ToString())
            .FirstOrDefault(s => s.Contains(expectedTypeToken));

        generatedCode.ShouldNotBeNull();
        generatedCode.ShouldContain(expectedSnippet);
    }
}

