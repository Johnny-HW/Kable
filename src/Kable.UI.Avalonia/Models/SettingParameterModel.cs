using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Kable.Protocol;

namespace Kable.UI.Avalonia.Models;

public partial class SettingParameterModel : ObservableObject
{
    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _commandPrefix = string.Empty;

    [ObservableProperty]
    private double _value;

    [ObservableProperty]
    private double _minValue;

    [ObservableProperty]
    private double _maxValue;

    [ObservableProperty]
    private double _step = 1.0;

    [ObservableProperty]
    private string _unit = string.Empty;

    [ObservableProperty]
    private double _scaleFactor = 10.0;

    [ObservableProperty]
    private string _lastAckMessage = "Ready";

    public int RawValue => (int)Math.Round(Value * ScaleFactor);

    public string HexRawValue => string.Create(CultureInfo.InvariantCulture, $"0x{RawValue:X4}");

    public string ConvertedPayloadPreview => string.Create(
        CultureInfo.InvariantCulture,
        $"{CommandPrefix}={Value:F1} (Raw: {HexRawValue} / {RawValue})");

    partial void OnValueChanged(double value)
    {
        OnPropertyChanged(nameof(RawValue));
        OnPropertyChanged(nameof(HexRawValue));
        OnPropertyChanged(nameof(ConvertedPayloadPreview));
    }

    public string BuildPayload() => string.Create(
        CultureInfo.InvariantCulture,
        $"{CommandPrefix}={Value:F1} RAW={HexRawValue}");

    public static SettingParameterModel FromDefinition(CommandDefinition def)
    {
        return new SettingParameterModel
        {
            Id = def.Id,
            DisplayName = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name,
            CommandPrefix = string.IsNullOrWhiteSpace(def.RequestPayload) ? $"SET {def.Id}" : def.RequestPayload,
            Value = def.DefaultValue,
            MinValue = def.MinValue,
            MaxValue = def.MaxValue,
            Step = def.Step > 0 ? def.Step : 1.0,
            Unit = def.Unit,
            ScaleFactor = def.ScaleFactor > 0 ? def.ScaleFactor : 1.0,
            LastAckMessage = "Ready"
        };
    }

    public CommandDefinition ToDefinition()
    {
        return new CommandDefinition(
            Id,
            DisplayName,
            CommandPrefix,
            string.Empty,
            Unit,
            Value,
            MinValue,
            MaxValue,
            Step,
            ScaleFactor);
    }
}
