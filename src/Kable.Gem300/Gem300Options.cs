namespace Kable.Gem300;

using System;
using Kable.Gem300.E87;

/// <summary>
/// Root configuration options for SEMI GEM300 services (E39 OSS and E87 CMS).
/// </summary>
public sealed class Gem300Options
{
    public E87Options E87 { get; set; } = new();
    public TimeProvider? TimeProvider { get; set; }
    public bool AutoRegisterHandlers { get; set; } = true;
}
