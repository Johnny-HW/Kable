namespace Kable.Gem.Tests.Modeling;

using System;
using Kable.Gem.Modeling;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemModelValidatorTests
{
    public static TheoryData<string, string> InvalidValidationScenarios()
    {
        var data = new TheoryData<string, string>();
        data.Add(
            """
            svids:
              - id: 100
                name: A
                format: U4
            dvids:
              - id: 100
                name: B
                format: U4
            """,
            "GEM_MODEL_DUPLICATE_VID");

        data.Add(
            """
            ceids:
              - id: 200
                name: Ev1
              - id: 200
                name: Ev2
            """,
            "GEM_MODEL_DUPLICATE_CEID");

        data.Add(
            """
            svids:
              - id: 100
                name: Temp
                format: F8
            reports:
              - rptid: 300
                vids: [100, 999]
            """,
            "GEM_MODEL_UNRESOLVED_VID");

        data.Add(
            """
            ceids:
              - id: 200
                name: Ev1
            eventLinks:
              - ceid: 200
                rptids: [999]
            """,
            "GEM_MODEL_UNRESOLVED_RPTID");

        data.Add(
            """
            svids:
              - id: 100
                name: Temp
                format: F8
            reports:
              300: [100]
            eventLinks:
              999: [300]
            """,
            "GEM_MODEL_UNRESOLVED_CEID");

        data.Add(
            """
            alarms:
              - id: 1
                text: Fault
                setEventId: 999
            """,
            "GEM_MODEL_UNRESOLVED_CEID");

        data.Add(
            """
            profile: Fab200mm
            svids:
              - id: VID_ASCII
                name: Temp
                format: F8
            """,
            "GEM_MODEL_ID_FORMAT");

        data.Add(
            """
            profile: Fab300mm
            dialect:
              IdFormat: U4
            ceids:
              - id: CEID_ASCII
                name: Ev1
            """,
            "GEM_MODEL_ID_FORMAT");

        data.Add(
            """
            profile: Fab200mm
            svids:
              - id: 70000
                name: OverflowId
                format: U4
            """,
            "GEM_MODEL_ID_OVERFLOW");

        data.Add(
            """
            ecids:
              - id: 500
                name: BadRange
                format: U2
                min: 100
                max: 50
                default: 75
            """,
            "GEM_MODEL_INVALID_ECID_BOUNDS");

        data.Add(
            """
            ecids:
              - id: 501
                name: OutOfRangeDefault
                format: I4
                min: -10
                max: 10
                default: 25
            """,
            "GEM_MODEL_INVALID_ECID_BOUNDS");

        data.Add(
            """
            ecids:
              - id: 502
                name: StringWithBounds
                format: A
                min: "A"
            """,
            "GEM_MODEL_INVALID_ECID_BOUNDS");

        data.Add(
            """
            roles:
              E30.Clock: 1001
              E30.ControlState: 1001
            """,
            "GEM_MODEL_DUPLICATE_ROLE_ID");

        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidValidationScenarios))]
    public void Validate_DetectsExpectedDiagnosticCode(string yaml, string expectedCode)
    {
        GemModelDocument doc = GemModelYamlLoader.Load(yaml);
        GemModelValidationResult result = GemModelValidator.Validate(doc);

        result.IsValid.ShouldBeFalse();
        result.Diagnostics.ShouldContain(d => string.Equals(d.Code, expectedCode, StringComparison.Ordinal));
    }
}
