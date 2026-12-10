namespace Kable.Gem300;

using System;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E94;

/// <summary>
/// Root configuration options for SEMI GEM300 services (E39, E87, E40, E94, E90, E116, and E157).
/// </summary>
public sealed class Gem300Options
{
    public E87Options E87 { get; set; } = new();
    public E40Options E40 { get; set; } = new();
    public E94Options E94 { get; set; } = new();
    public TimeProvider? TimeProvider { get; set; }
    public bool AutoRegisterHandlers { get; set; } = true;
}
