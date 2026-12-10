namespace Kable.Gem300.E94;

/// <summary>
/// Configuration options governing SEMI E94 Control Job Management behavior.
/// </summary>
public sealed class E94Options
{
    public int MaxQueueCapacity { get; set; } = 32;

    public bool AutoSelectOnQueued { get; set; } = true;

    public bool AutoAccessCarriers { get; set; } = true;
}
