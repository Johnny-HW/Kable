namespace Kable.Eda;

using System;
using Kable.Eda.E132;
using Kable.Eda.E134;

/// <summary>
/// Unified configuration options for SEMI Interface A / EDA services (E125, E132, E134).
/// </summary>
public sealed class EdaOptions
{
    public string EquipmentId { get; set; } = "Equipment-1";
    public bool AutoObserveGemTransport { get; set; } = true;
    public TimeProvider? TimeProvider { get; set; }
    public E132Options E132 { get; } = new();
    public E134Options E134 { get; } = new();

    internal void NormalizeAndValidate()
    {
        if (TimeProvider is not null)
        {
            E132.TimeProvider ??= TimeProvider;
            E134.TimeProvider ??= TimeProvider;
        }

        E132.Validate();
        E134.Validate();
    }
}
