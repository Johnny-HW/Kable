using System;
using System.Globalization;
using System.Text;
using Kable.Observability;

namespace Kable.UI.Avalonia.ViewModels;

internal static class PacketDisplayFactory
{
    internal static string FormatAsciiPreview(in PacketTraceRecord trace, byte[] raw)
    {
        return trace.ParsedText ?? Encoding.ASCII.GetString(raw)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    internal static PacketDisplayModel Create(in PacketTraceRecord trace, byte[] raw, string asciiPreview)
    {
        return new PacketDisplayModel
        {
            SequenceNo = trace.SequenceNo,
            Timestamp = trace.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            Direction = trace.Direction == PacketDirection.Tx ? "TX ➡" : "RX ⬅",
            DeviceId = trace.DeviceId,
            Kind = trace.Tag.Length > 0 ? trace.Tag : trace.Kind.ToString(),
            Length = raw.Length,
            AsciiPreview = asciiPreview,
            HexDump = HexDumpFormatter.Format(raw),
            LatencyMs = trace.Latency > TimeSpan.Zero
                ? string.Create(CultureInfo.InvariantCulture, $"{trace.Latency.TotalMilliseconds:F1} ms")
                : "-"
        };
    }
}
