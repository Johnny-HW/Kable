namespace Kable.Tests.Cases.Observability;

using System;
using System.IO;
using System.Threading.Tasks;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PcapObserverLifecycleTests
{
    private static readonly DateTime FixedUtc = TestClock.DefaultUtcStart.UtcDateTime;

    private static PacketTraceRecord Trace(byte[] bytes, TrafficKind kind = TrafficKind.AperiodicCommand) =>
        new(FixedUtc, PacketDirection.Rx, kind, "TEST", bytes, null, TimeSpan.Zero);

    [Fact]
    public async Task Dispose_DrainsOwnedSnapshotsInOrder_AndCompletesReaders()
    {
        var stream = new ControlledPcapStream();
        var observer = new PcapStreamObserver(stream, new());
        byte[] bytes = [1, 2];
        observer.OnPacketTrace(Trace(bytes));
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bytes[0] = 99;
        observer.OnPacketTrace(Trace([3, 4]));
        var first = observer.DisposeAsync().AsTask();
        var second = observer.DisposeAsync().AsTask();
        first.IsCompleted.ShouldBeFalse();
        stream.Release.TrySetResult(true);
        await Task.WhenAll(first, second);
        await observer.Completion;
        var data = stream.ToArray();
        data[40].ShouldBe((byte)1);
        data[58].ShouldBe((byte)3);
        while (observer.CommandStream.TryRead(out _)) { }
        await observer.CommandStream.Completion;
        await observer.AlarmStream.Completion;
        await observer.PeriodicStream.Completion;
        stream.DisposeCount.ShouldBe(1);
        observer.OnPacketTrace(Trace([5]));
        observer.CommandStream.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Overflow_FailsRecordingWithoutThrowingOnProducer()
    {
        var stream = new ControlledPcapStream();
        var observer = new PcapStreamObserver(stream, new() { RecordingCapacity = 1 });
        observer.OnPacketTrace(Trace([1]));
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        observer.OnPacketTrace(Trace([2]));
        observer.OnPacketTrace(Trace([3]));
        observer.LastError.ShouldBeOfType<IOException>();
        observer.OnPacketTrace(Trace([4]));
        stream.Release.TrySetResult(true);
        await Should.ThrowAsync<IOException>(() => observer.Completion);
        await Should.ThrowAsync<IOException>(() => observer.DisposeAsync().AsTask());
        while (observer.CommandStream.TryRead(out _)) { }
        await Should.ThrowAsync<IOException>(() => observer.CommandStream.Completion);
        stream.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public async Task DiskFailure_IsObservable_AndDisposesStream()
    {
        var stream = new ControlledPcapStream { FailWrite = true };
        stream.Release.TrySetResult(true);
        var observer = new PcapStreamObserver(stream, new());
        observer.OnPacketTrace(Trace([1]));
        await Should.ThrowAsync<IOException>(() => observer.Completion);
        observer.LastError.ShouldBeOfType<IOException>();
        await Should.ThrowAsync<IOException>(() => observer.DisposeAsync().AsTask());
        stream.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public async Task UnconsumedStreams_AreBoundedAndCountOldestDrops()
    {
        var stream = new ControlledPcapStream();
        var observer = new PcapStreamObserver(stream, new()
        {
            CommandCapacity = 1, PeriodicCapacity = 1, AlarmCapacity = 1
        });
        foreach (var kind in Enum.GetValues<TrafficKind>())
        {
            observer.OnPacketTrace(Trace([1], kind));
            observer.OnPacketTrace(Trace([2], kind));
        }
        observer.DroppedCommandCount.ShouldBe(1);
        observer.DroppedPeriodicCount.ShouldBe(1);
        observer.DroppedAlarmCount.ShouldBe(1);
        observer.CommandStream.TryRead(out var last).ShouldBeTrue();
        last.RawBytes.Span[0].ShouldBe((byte)2);
        observer.CommandStream.TryRead(out _).ShouldBeFalse();
        stream.Release.TrySetResult(true);
        await observer.DisposeAsync();
    }

    [Fact]
    public async Task Snapshot_TruncatesCaptureButRetainsOriginalLength()
    {
        var stream = new ControlledPcapStream();
        stream.Release.TrySetResult(true);
        var observer = new PcapStreamObserver(stream, new());
        observer.OnPacketTrace(Trace(new byte[70000]));
        await observer.DisposeAsync();
        var data = stream.ToArray();
        BitConverter.ToUInt32(data, 32).ShouldBe(65535u);
        BitConverter.ToUInt32(data, 36).ShouldBe(70000u);
        data.Length.ShouldBe(24 + 16 + 65535);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    [InlineData(2, 0)]
    [InlineData(2, -1)]
    [InlineData(3, 0)]
    [InlineData(3, -1)]
    public void InvalidCapacity_IsRejected(int option, int capacity)
    {
        var options = new PcapStreamObserverOptions();
        switch (option)
        {
            case 0: options.RecordingCapacity = capacity; break;
            case 1: options.CommandCapacity = capacity; break;
            case 2: options.PeriodicCapacity = capacity; break;
            case 3: options.AlarmCapacity = capacity; break;
        }
        using var stream = new MemoryStream();
        Should.Throw<ArgumentOutOfRangeException>(() => new PcapStreamObserver(stream, options));
    }
}
