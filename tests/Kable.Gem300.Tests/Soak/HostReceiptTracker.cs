namespace Kable.Gem300.Tests.Soak;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem300.Host;

internal sealed class HostReceiptTracker
{
    private readonly object _sync = new();
    private readonly List<uint> _sequences = [];
    private readonly List<bool> _alarms = [];
    private int _expectedSeqCount;
    private int _expectedAlarmCount;
    private TaskCompletionSource _allReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Attach(Gem300HostSimulator host)
    {
        host.Gem.EventReportReceived += (_, e) =>
        {
            if (e.Ceid.NumericValue != RealTcpGem300Rig.SoakStepCeid ||
                e.Reports.Count == 0 ||
                e.Reports[0].Values.Count == 0)
            {
                return;
            }

            uint seq = e.Reports[0].Values[0].GetU4();
            lock (_sync)
            {
                _sequences.Add(seq);
                CheckCompletionLocked();
            }
        };

        host.Gem.AlarmReportReceived += (_, a) =>
        {
            if (a.AlarmId.NumericValue != RealTcpGem300Rig.ChamberAlarmId)
            {
                return;
            }

            lock (_sync)
            {
                _alarms.Add(a.IsSet);
                CheckCompletionLocked();
            }
        };
    }

    public Task WaitForCountsAsync(int expectedSeqCount, int expectedAlarmCount, TimeSpan timeout)
    {
        lock (_sync)
        {
            _expectedSeqCount = expectedSeqCount;
            _expectedAlarmCount = expectedAlarmCount;
            if (_sequences.Count >= _expectedSeqCount && _alarms.Count >= _expectedAlarmCount)
            {
                return Task.CompletedTask;
            }

            _allReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return _allReceived.Task.WaitAsync(timeout);
    }

    public (List<uint> Sequences, List<bool> Alarms) Snapshot()
    {
        lock (_sync)
        {
            return ([.. _sequences], [.. _alarms]);
        }
    }

    private void CheckCompletionLocked()
    {
        if (_expectedSeqCount > 0 &&
            _sequences.Count >= _expectedSeqCount &&
            _alarms.Count >= _expectedAlarmCount)
        {
            _allReceived.TrySetResult();
        }
    }
}
