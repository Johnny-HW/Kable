using CommunityToolkit.Mvvm.ComponentModel;
using Kable.Observability;
using Kable.Protocol;

namespace Kable.UI.Avalonia.Models;

public partial class PacketCatalogItem : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private TrafficKind _kind = TrafficKind.AperiodicCommand;

    [ObservableProperty]
    private string _commandPayload = string.Empty;

    [ObservableProperty]
    private string _responseTemplate = string.Empty;

    [ObservableProperty]
    private int _intervalMs = 100;

    [ObservableProperty]
    private string _unit = string.Empty;

    [ObservableProperty]
    private double _simulatedBaseValue = 25.0;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private string _currentSettingValue = string.Empty;

    public bool IsPeriodic => Kind == TrafficKind.PeriodicTelemetry;
    public bool IsAperiodic => Kind == TrafficKind.AperiodicCommand;
    public bool IsAlarm => Kind == TrafficKind.SpontaneousAlarm;

    partial void OnKindChanged(TrafficKind value)
    {
        OnPropertyChanged(nameof(IsPeriodic));
        OnPropertyChanged(nameof(IsAperiodic));
        OnPropertyChanged(nameof(IsAlarm));
    }

    public ScheduledCommandItem ToScheduledItem()
    {
        var def = new CommandDefinition(
            Id,
            Name,
            CommandPayload,
            ResponseTemplate,
            Unit,
            SimulatedBaseValue);

        var mode = Kind switch
        {
            TrafficKind.PeriodicTelemetry => CommandExecutionMode.Periodic,
            _ => CommandExecutionMode.Aperiodic
        };

        return new ScheduledCommandItem(def, mode, IntervalMs, IsEnabled);
    }

    public static PacketCatalogItem FromScheduledItem(ScheduledCommandItem item)
    {
        return new PacketCatalogItem
        {
            Id = item.Definition.Id,
            Name = item.Definition.Name,
            Kind = item.Mode == CommandExecutionMode.Periodic
                ? TrafficKind.PeriodicTelemetry
                : TrafficKind.AperiodicCommand,
            CommandPayload = item.Definition.RequestPayload,
            ResponseTemplate = item.Definition.ResponsePayload,
            IntervalMs = item.IntervalMs,
            Unit = item.Definition.Unit,
            SimulatedBaseValue = item.Definition.DefaultValue,
            IsEnabled = item.IsEnabled
        };
    }
}
