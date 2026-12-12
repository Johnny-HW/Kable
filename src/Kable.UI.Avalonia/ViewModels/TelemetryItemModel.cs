using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Kable.UI.Avalonia.ViewModels;

public sealed class TelemetryItemModel : ObservableObject
{
    public string ParameterName { get; set; } = string.Empty;

    private string _value = string.Empty;
    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }

    private string _unit = string.Empty;
    public string Unit
    {
        get => _unit;
        set => SetProperty(ref _unit, value);
    }

    private double _frequencyHz;
    public double FrequencyHz
    {
        get => _frequencyHz;
        set => SetProperty(ref _frequencyHz, value);
    }

    private string _lastUpdated = string.Empty;
    public string LastUpdated
    {
        get => _lastUpdated;
        set => SetProperty(ref _lastUpdated, value);
    }

    internal long UpdateCount;
    internal DateTime LastReceivedUtc;
}
