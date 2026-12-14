namespace Kable.Tests.Cases.Transports.Lifecycle;

using System.IO.Pipelines;
using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.Core.Transports;
using NSubstitute;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class StreamConnectionLifetimeTests
{
    [Fact]
    public async Task Cleanup_attempts_every_resource_and_shares_the_failure_between_disposers()
    {
        var input = Substitute.For<PipeReader>();
        var output = Substitute.For<PipeWriter>();
        input.CompleteAsync(Arg.Any<Exception?>()).Returns(_ => new ValueTask(Task.FromException(new IOException("reader"))));
        output.CompleteAsync(Arg.Any<Exception?>()).Returns(_ => new ValueTask(Task.FromException(new IOException("writer"))));
        using var stream = new MemoryStream();
        var closed = 0;
        var lifetime = new StreamConnectionLifetime(stream, input, output, () => closed++);
        using var registration = lifetime.Closed.Register(() => throw new InvalidOperationException("cancel callback"));
        var first = lifetime.DisposeAsync().AsTask();
        var second = lifetime.DisposeAsync().AsTask();
        first.ShouldBeSameAs(second);
        var error = await Should.ThrowAsync<AggregateException>(() => first);
        error.InnerExceptions.Count.ShouldBe(3);
        closed.ShouldBe(1);
        stream.CanWrite.ShouldBeFalse();
        lifetime.Closed.IsCancellationRequested.ShouldBeTrue();
        await input.Received(1).CompleteAsync(Arg.Any<Exception?>());
        await output.Received(1).CompleteAsync(Arg.Any<Exception?>());
    }

    [Fact]
    public async Task Concurrent_disposal_waits_for_transport_abort_to_finish()
    {
        var entered = new AsyncTestSignal();
        using var release = new ManualResetEventSlim();
        using var stream = new MemoryStream();
        var lifetime = new StreamConnectionLifetime(stream, Substitute.For<PipeReader>(), Substitute.For<PipeWriter>(), () =>
        {
            entered.Set();
            // Model a synchronous OS close still in progress on another thread.
            if (!release.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Test close was not released.");
            }
        });
        var aborting = Task.Run(lifetime.Abort);
        await entered.WaitAsync(TimeSpan.FromSeconds(2));
        var disposing = Task.Run(async () => await lifetime.DisposeAsync());
        try
        {
            await Task.Yield();
            disposing.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            release.Set();
        }
        await Task.WhenAll(aborting, disposing).WaitAsync(TimeSpan.FromSeconds(2));
        stream.CanWrite.ShouldBeFalse();
    }
}
