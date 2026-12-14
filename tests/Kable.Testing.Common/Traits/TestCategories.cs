namespace Common.Testing.Traits;

/// <summary>
/// Standard xUnit <c>[Trait]</c> keys and category values defined by ADR-0008.
/// </summary>
public static class TestCategories
{
    /// <summary>Trait key for test classification.</summary>
    public const string Category = "Category";

    /// <summary>Fast deterministic unit tests with no external I/O or wall-clock waits.</summary>
    public const string Unit = "Unit";

    /// <summary>Tests exercising real filesystem, OS probes, process boundaries, or real elapsed time.</summary>
    public const string Integration = "Integration";

    /// <summary>WPF or Avalonia UI thread and rendering tests.</summary>
    public const string UI = "UI";

    /// <summary>Architecture fitness tests (e.g. ArchUnitNET).</summary>
    public const string Architecture = "Architecture";

    /// <summary>Physical hardware or driver-in-the-loop tests.</summary>
    public const string Hardware = "Hardware";
}
