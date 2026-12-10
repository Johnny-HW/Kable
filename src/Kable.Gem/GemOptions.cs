namespace Kable.Gem;

using System;
using Kable.Gem.Abstractions;
using Kable.Gem.Dialects;
using Kable.Gem.States;

/// <summary>
/// Configuration options for a SEMI E30 GEM equipment node.
/// </summary>
public sealed class GemOptions
{
    public string ModelName { get; set; } = "Kable.Gem";
    public string SoftwareRevision { get; set; } = "3.0.2";
    public ushort DeviceId { get; set; }
    public TimeSpan EstablishCommDelay { get; set; } = TimeSpan.FromSeconds(10);
    public GemControlState DefaultControlState { get; set; } = GemControlState.OnlineRemote;
    public int MaxSpoolTransmit { get; set; }
    public int MaxSpoolCount { get; set; } = 10_000;
    public GemSpoolFullPolicy SpoolFullPolicy { get; set; } = GemSpoolFullPolicy.Overwrite;
    public string? SpoolDatabasePath { get; set; }
    public TimeProvider? TimeProvider { get; set; }
    public GemDialectOptions Dialect { get; set; } = new();
    public bool RegisterDevelopmentDefaults { get; set; } = true;
}
