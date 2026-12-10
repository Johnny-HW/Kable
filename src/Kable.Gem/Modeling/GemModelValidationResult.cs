namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;

/// <summary>
/// Diagnostic severity for declarative GEM model validation.
/// </summary>
public enum GemModelDiagnosticSeverity
{
    Warning = 0,
    Error = 1
}

/// <summary>
/// Structured diagnostic entry reported by <see cref="GemModelValidator"/>.
/// </summary>
public sealed record GemModelDiagnostic(
    string Code,
    string Message,
    string Path,
    GemModelDiagnosticSeverity Severity = GemModelDiagnosticSeverity.Error);

/// <summary>
/// Validation outcome returned by <see cref="GemModelValidator.Validate"/>.
/// </summary>
public sealed record GemModelValidationResult(IReadOnlyList<GemModelDiagnostic> Diagnostics)
{
    public bool HasErrors
    {
        get
        {
            for (int i = 0; i < Diagnostics.Count; i++)
            {
                if (Diagnostics[i].Severity == GemModelDiagnosticSeverity.Error)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public bool IsValid => !HasErrors;
}

/// <summary>
/// Exception thrown when applying an invalid <see cref="GemModelDocument"/> to an engine.
/// </summary>
public sealed class GemModelValidationException : InvalidOperationException
{
    public GemModelValidationException(GemModelValidationResult validationResult)
        : base(BuildMessage(validationResult))
    {
        ValidationResult = validationResult;
    }

    public GemModelValidationResult ValidationResult { get; }

    private static string BuildMessage(GemModelValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Diagnostics.Count == 0)
        {
            return "GEM model validation failed.";
        }

        GemModelDiagnostic first = result.Diagnostics[0];
        return $"GEM model validation failed with {result.Diagnostics.Count} diagnostic(s). First: [{first.Code}] {first.Path}: {first.Message}";
    }
}
