namespace Kable.Tests.Cases.Engine.Alarms;

using Kable.Engine;
using Kable.Engine.Alarms;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class AlarmSpoolWorkerTests
{
    [Fact]
    public async Task Worker_owns_queue_persistence_and_final_accounting()
    {
        var saved = new List<string>();
        var worker = new AlarmSpoolWorker<string>(new KableSessionOptions<string>
        {
            AlarmOverflowMode = AlarmOverflowMode.SpoolToStorage,
            OnAlarmOverflowAsync = (message, _) => { saved.Add(message); return new ValueTask<bool>(true); }
        }, null, error => throw new InvalidOperationException("Unexpected failure", error));
        worker.TryEnqueue("one").ShouldBeTrue();
        worker.TryEnqueue("two").ShouldBeTrue();
        worker.Complete();
        worker.Start(default);
        await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        saved.ShouldBe(new[] { "one", "two" });
        worker.Summary.StoredCount.ShouldBe(2);
        worker.Summary.InDoubtCount.ShouldBe(0);
        worker.Summary.UnprocessedCount.ShouldBe(0);
    }
}
