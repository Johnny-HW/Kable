using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Kable.UI.Avalonia.ViewModels;

namespace Kable.UI.Avalonia.Services;

public interface IPacketLogExportService
{
    Task<string?> ExportPacketsWithDialogAsync(
        IEnumerable<PacketDisplayModel> packets,
        string dialogTitle,
        string defaultFilePrefix,
        string logHeaderTitle,
        CancellationToken cancellationToken = default);
}

public static class PacketLogFormatter
{
    public static string Format(IEnumerable<PacketDisplayModel> packets, string logHeaderTitle)
    {
        ArgumentNullException.ThrowIfNull(packets);

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# {logHeaderTitle}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Exported at: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        sb.AppendLine("# Seq | Time | Direction | Device | Kind | Length | Latency | Payload");
        sb.AppendLine(new string('-', 90));

        foreach (var pkt in packets)
        {
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"[{pkt.SequenceNo,5}] {pkt.Timestamp} | {pkt.Direction} | {pkt.DeviceId,-12} | {pkt.Kind,-18} | {pkt.Length,4}B | {pkt.LatencyMs,7} | {pkt.AsciiPreview}");
        }

        return sb.ToString();
    }
}

public sealed class AvaloniaPacketLogExportService : IPacketLogExportService
{
    private static readonly FilePickerFileType[] ExportFileTypes =
    [
        new FilePickerFileType("Log Files") { Patterns = ["*.log"] },
        new FilePickerFileType("CSV Files") { Patterns = ["*.csv"] },
        new FilePickerFileType("Text Files") { Patterns = ["*.txt"] },
        FilePickerFileTypes.All
    ];

    public static AvaloniaPacketLogExportService Instance { get; } = new();

    public async Task<string?> ExportPacketsWithDialogAsync(
        IEnumerable<PacketDisplayModel> packets,
        string dialogTitle,
        string defaultFilePrefix,
        string logHeaderTitle,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packets);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            return null;
        }

        var suggestedName = string.Create(CultureInfo.InvariantCulture, $"{defaultFilePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}.log");
        var options = new FilePickerSaveOptions
        {
            Title = dialogTitle,
            SuggestedFileName = suggestedName,
            DefaultExtension = "log",
            FileTypeChoices = ExportFileTypes
        };

        using var file = await window.StorageProvider.SaveFilePickerAsync(options);
        if (file is null)
        {
            return null;
        }

        string formatted = PacketLogFormatter.Format(packets, logHeaderTitle);
        string? localPath = file.TryGetLocalPath();
        if (!string.IsNullOrEmpty(localPath))
        {
            await File.WriteAllTextAsync(localPath, formatted, Encoding.UTF8, cancellationToken);
            return localPath;
        }

        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(formatted), cancellationToken);
        return file.Name;
    }
}
