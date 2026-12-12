using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Avalonia.Models;
using Kable.UI.Avalonia.ViewModels;

namespace Kable.UI.Avalonia.Services;

internal static class VirtualTelemetryEmitter
{
    internal static void EmitDueTelemetryItems(
        CommTerminalViewModel terminal,
        PacketCatalogItem[] catalog,
        Dictionary<string, DateTime> itemLastSent,
        DateTime now,
        double speed,
        string deviceId,
        CancellationToken token)
    {
        foreach (var item in catalog)
        {
            if (token.IsCancellationRequested)
            {
                break;
            }

            if (!item.IsEnabled || item.Kind != TrafficKind.PeriodicTelemetry)
            {
                continue;
            }

            double effectiveInterval = Math.Max(40.0, Math.Max(100, item.IntervalMs) / speed);
            if (itemLastSent.TryGetValue(item.Id, out var last) && (now - last).TotalMilliseconds < effectiveInterval)
            {
                continue;
            }

            itemLastSent[item.Id] = now;
            double noise = (Random.Shared.NextDouble() - 0.5) * 0.8;
            double simulatedVal = Math.Round(item.SimulatedBaseValue + noise, 2);
            string textPayload = simulatedVal.ToString(CultureInfo.InvariantCulture);
            string rawLine = string.IsNullOrEmpty(item.Unit)
                ? $"{item.Name}: {textPayload}"
                : $"{item.Name}: {textPayload} {item.Unit}";

            terminal.OnPacketTrace(new PacketTraceRecord(
                now,
                PacketDirection.Rx,
                TrafficKind.PeriodicTelemetry,
                item.Name,
                Encoding.UTF8.GetBytes(rawLine),
                textPayload,
                TimeSpan.FromMilliseconds(Random.Shared.Next(1, 4)),
                LogLevel.Information,
                deviceId));
        }
    }

    internal static void MaybeEmitSpontaneousAlarm(CommTerminalViewModel terminal, DateTime now, string deviceId)
    {
        if (Random.Shared.Next(0, 120) != 7)
        {
            return;
        }

        const string almText = "ALM_WARN: Flow Sensor Jitter detected";
        terminal.OnPacketTrace(new PacketTraceRecord(
            now,
            PacketDirection.Rx,
            TrafficKind.SpontaneousAlarm,
            "FLOW_JITTER",
            Encoding.UTF8.GetBytes(almText),
            almText,
            TimeSpan.Zero,
            LogLevel.Warning,
            deviceId));
    }
}
