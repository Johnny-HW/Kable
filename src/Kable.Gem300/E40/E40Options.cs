namespace Kable.Gem300.E40;

/// <summary>
/// Configuration options governing SEMI E40 Process Job Management behavior.
/// </summary>
public sealed class E40Options
{
    public int MaxQueueCapacity { get; set; } = 64;

    public bool AutoCompleteTransientStates { get; set; } = true;

    public bool AllowAutoCreatedCarriers { get; set; } = true;
}
