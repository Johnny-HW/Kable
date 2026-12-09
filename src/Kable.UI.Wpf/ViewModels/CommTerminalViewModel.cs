namespace Kable.UI.Wpf.ViewModels;

using System;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Kable.Core;
using Kable.Observability;

/// <summary>
/// 수시 명령(CommandConsole), 상시 텔레메트리(TelemetryStream), 알람(AlarmList)을 조립한 복합 터미널 뷰모델입니다.
/// 각 컴포넌트 뷰모델을 외부에 공개하여 개별 바인딩할 수도 있고, 복합 뷰에서 통합 바인딩할 수도 있습니다.
/// </summary>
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
        // 모든 원본 패킷(상시, 수시, 알람)을 공통 원본 로그 스트림에 단 한 번만 전달합니다.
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
