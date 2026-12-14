namespace Kable.Tests.Cases.Engine.Lifecycle;

using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Tests.Fixtures;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ConcurrentStartCancellationTests
{
    [Fact]
    public async Task CancelingOneWaiter_PreservesStarterAndOtherWaiters()
    {
        var factory = new GatedFactory();
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());
        var starter = session.StartAsync().AsTask();
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var canceledWaiter = session.StartAsync(cancellation.Token).AsTask();
        var otherWaiter = session.StartAsync().AsTask();

        try
        {
            cancellation.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => canceledWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
            starter.IsCompleted.ShouldBeFalse();
            otherWaiter.IsCompleted.ShouldBeFalse();
            factory.ConnectionToken.IsCancellationRequested.ShouldBeFalse();
            session.State.ShouldBe(SessionLifecycleState.Starting);
            factory.Calls.ShouldBe(1);
        }
        finally
        {
            factory.Gate.TrySetResult(true);
            await Task.WhenAll(starter, otherWaiter).WaitAsync(TimeSpan.FromSeconds(5));
        }

        session.IsConnected.ShouldBeTrue();
        factory.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task AlreadyCanceledWaiter_DoesNotAffectSharedConnection()
    {
        var factory = new GatedFactory();
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());
        var starter = session.StartAsync().AsTask();
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await Should.ThrowAsync<OperationCanceledException>(async () => await session.StartAsync(cancellation.Token));
            factory.ConnectionToken.IsCancellationRequested.ShouldBeFalse();
            factory.Calls.ShouldBe(1);
        }
        finally
        {
            factory.Gate.TrySetResult(true);
            await starter.WaitAsync(TimeSpan.FromSeconds(5));
        }
        session.IsConnected.ShouldBeTrue();
    }

    [Fact]
    public async Task ConnectionFailure_IsSharedWithUncanceledWaiters()
    {
        var expected = new InvalidOperationException("Injected connect failure");
        var factory = new GatedFactory { Failure = expected };
        var session = new KableSession<string>(factory, new AsciiLineCodec());
        try
        {
            var starter = session.StartAsync().AsTask();
            await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var waiter = session.StartAsync().AsTask();
            factory.Gate.TrySetResult(true);
            (await Should.ThrowAsync<InvalidOperationException>(() => starter)).ShouldBeSameAs(expected);
            (await Should.ThrowAsync<InvalidOperationException>(() => waiter)).ShouldBeSameAs(expected);
            factory.Calls.ShouldBe(1);
            session.IsConnected.ShouldBeFalse();
        }
        finally
        {
            factory.Gate.TrySetResult(true);
            (await Should.ThrowAsync<InvalidOperationException>(async () => await session.DisposeAsync())).ShouldBeSameAs(expected);
        }
    }

    [Fact]
    public async Task CanceledWaiter_RemainsCanceledWhenOtherCallersReceiveConnectionFailure()
    {
        var expected = new InvalidOperationException("Injected connect failure");
        var factory = new GatedFactory { Failure = expected };
        var session = new KableSession<string>(factory, new AsciiLineCodec());
        using var cancellation = new CancellationTokenSource();
        var starter = session.StartAsync().AsTask();
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var canceled = session.StartAsync(cancellation.Token).AsTask();
        var other = session.StartAsync().AsTask();
        try
        {
            cancellation.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => canceled);
            factory.Gate.TrySetResult(true);
            (await Should.ThrowAsync<InvalidOperationException>(() => starter)).ShouldBeSameAs(expected);
            (await Should.ThrowAsync<InvalidOperationException>(() => other)).ShouldBeSameAs(expected);
        }
        finally
        {
            factory.Gate.TrySetResult(true);
            await Should.ThrowAsync<InvalidOperationException>(() => session.DisposeAsync().AsTask());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownWhileConnecting_CancelsWaitersAndCompletes(bool dispose)
    {
        var factory = new GatedFactory();
        var session = new KableSession<string>(factory, new AsciiLineCodec());
        var starter = session.StartAsync().AsTask();
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiter = session.StartAsync().AsTask();
        try
        {
            var shutdown = dispose ? session.DisposeAsync().AsTask() : session.StopAsync().AsTask();
            await Should.ThrowAsync<OperationCanceledException>(() => starter.WaitAsync(TimeSpan.FromSeconds(5)));
            await Should.ThrowAsync<OperationCanceledException>(() => waiter.WaitAsync(TimeSpan.FromSeconds(5)));
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
            session.IsConnected.ShouldBeFalse();
            session.State.ShouldBe(dispose ? SessionLifecycleState.Disposed : SessionLifecycleState.Stopped);
        }
        finally { await session.DisposeAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownWithUncooperativeFactory_InterruptsWaiterBeforeConnectCompletes(bool dispose)
    {
        var factory = new GatedFactory { IgnoreCancellation = true };
        var session = new KableSession<string>(factory, new AsciiLineCodec());
        var starter = session.StartAsync().AsTask();
        await factory.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiter = session.StartAsync().AsTask();
        try
        {
            var shutdown = dispose ? session.DisposeAsync().AsTask() : session.StopAsync().AsTask();
            await Should.ThrowAsync<OperationCanceledException>(() => waiter.WaitAsync(TimeSpan.FromSeconds(5)));
            starter.IsCompleted.ShouldBeFalse();
            factory.Gate.TrySetResult(true);
            await Should.ThrowAsync<OperationCanceledException>(() => starter.WaitAsync(TimeSpan.FromSeconds(5)));
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
            session.IsConnected.ShouldBeFalse();
        }
        finally
        {
            factory.Gate.TrySetResult(true);
            await session.DisposeAsync();
        }
    }

    private sealed class GatedFactory : IConnectionFactory
    {
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ConnectionToken { get; private set; }
        public Exception? Failure { get; init; }
        public bool IgnoreCancellation { get; init; }
        public int Calls { get; private set; }

        public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
        {
            Calls++;
            ConnectionToken = ct;
            Entered.TrySetResult(true);
            if (IgnoreCancellation) await Gate.Task;
            else await Gate.Task.WaitAsync(ct);
            if (Failure != null) throw Failure;
            return new TestMemoryConnectionContext();
        }
    }
}
