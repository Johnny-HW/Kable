namespace Kable.Gem300.E84;

using System;

/// <summary>
/// SEMI E84 PIO handshake timer thresholds (TP1..TP6, TD0, TD1) and time source.
/// </summary>
public sealed class E84Options
{
    public TimeSpan TP1 { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan TP2 { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan TP3 { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan TP4 { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan TP5 { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan TP6 { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan TD0 { get; set; } = TimeSpan.Zero;
    public TimeSpan TD1 { get; set; } = TimeSpan.Zero;
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}
