using System;
using System.Threading.Channels;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Kable.Core;
using Kable.Observability;

namespace Kable.UI.Avalonia.ViewModels;

public sealed partial class CommTerminalViewModel : ObservableObject, ICommObserver, IDisposable
{
    public CommandConsoleViewModel CommandConsole { get; }
    public TelemetryStreamViewModel TelemetryStream { get; }
    public AlarmListViewModel AlarmList { get; }

    public ChannelReader<PacketTraceRecord> CommandStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> AlarmStream => throw new NotSupportedException();

    public event Action<string, string, string>? TelemetryUpdated;

    public event Func<string, Task>? ManualSendRequested
    {
        add => CommandConsole.ManualSendRequested += value;
        remove => CommandConsole.ManualSendRequested -= value;
    }

    public CommTerminalViewModel(Dispatcher? dispatcher = null, int maxLogCount = 1000)
    {
        CommandConsole = new CommandConsoleViewModel(dispatcher, maxLogCount);
        TelemetryStream = new TelemetryStreamViewModel(dispatcher, maxLogCount);
        AlarmList = new AlarmListViewModel(dispatcher);
    }

    public void OnPacketTrace(in PacketTraceRecord trace)
    {
        TelemetryStream.RawLogStream.OnPacketTrace(in trace);

        switch (trace.Kind)
        {
            case TrafficKind.AperiodicCommand:
                CommandConsole.OnPacketTrace(in trace);
                break;
            case TrafficKind.PeriodicTelemetry:
                string unit = TelemetryStream.OnPacketTraceCore(in trace, forwardToRawLog: false);
                TelemetryUpdated?.Invoke(trace.Tag, trace.ParsedText ?? string.Empty, unit);
                break;
            case TrafficKind.SpontaneousAlarm:
                AlarmList.OnPacketTrace(in trace);
                break;
        }
    }

    public void Dispose()
    {
        TelemetryStream.Dispose();
    }
}
