using CommunityToolkit.Mvvm.ComponentModel;

namespace Kable.UI.Avalonia.ViewModels;

public sealed class AlarmDisplayModel : ObservableObject
{
    public string AlarmCode { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string SeverityColor { get; set; } = "#F38BA8";
    public string Message { get; set; } = string.Empty;
    public string Timestamp { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string State { get; set; } = "Active";
}
