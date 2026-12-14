namespace Kable.Transport.Ipc.Tests;

using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.Transport.Ipc;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class LifetimeRegressionTests
{
    [Fact]
    public async Task DisposeAsync_ConcurrentCalls_ShareCompletion()
    {
        var stream = new DelayedDisposeStream();
        var context = new IpcNamedPipeConnectionContext(stream, "test");
        var first = context.DisposeAsync().AsTask();
        await stream.Started.WaitAsync(TimeSpan.FromSeconds(5));
        var second = context.DisposeAsync().AsTask();
        second.IsCompleted.ShouldBeFalse();
        stream.Finish.Set();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class DelayedDisposeStream : MemoryStream
    {
        public AsyncTestSignal Started { get; } = new();
        public AsyncTestSignal Finish { get; } = new();

        public override async ValueTask DisposeAsync()
        {
            Started.Set();
            await Finish.WaitAsync();
            await base.DisposeAsync();
        }
    }

    [Fact]
    public async Task Abort_BeforeDispose_DoesNotSkipCleanup()
    {
        var context = new IpcNamedPipeConnectionContext(new MemoryStream(), "test");
        context.Abort("test");
        await context.DisposeAsync();
        await context.DisposeAsync();
        context.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();
        context.Abort("after dispose");
    }

    [Fact]
    public async Task LeaveOpen_PipeCompletion_KeepsStreamAliveUntilContextDispose()
    {
        var stream = new TrackingDisposeStream();
        var context = new IpcNamedPipeConnectionContext(stream, "test");

        await context.Input.CompleteAsync();
        await context.Output.CompleteAsync();
        stream.AsyncDisposeCount.ShouldBe(0);
        stream.CanRead.ShouldBeTrue();

        context.Abort("test");
        await Task.WhenAll(context.DisposeAsync().AsTask(), context.DisposeAsync().AsTask());
        stream.AsyncDisposeCount.ShouldBe(1);
        context.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => context.Output.GetMemory(1));
        context.Abort("after dispose");
    }

    private sealed class TrackingDisposeStream : MemoryStream
    {
        public int AsyncDisposeCount { get; private set; }

        public override ValueTask DisposeAsync()
        {
            AsyncDisposeCount++;
            return base.DisposeAsync();
        }
    }

    [Fact]
    public async Task Stop_DuringPendingAccept_LeavesTransferredConnectionOpen()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string name = "kable_lifetime_" + Guid.NewGuid().ToString("N");
        await using var listener = new IpcNamedPipeServerListener(name);
        var accepting = listener.AcceptAsync(deadline.Token).AsTask();
        await using var client = await new IpcNamedPipeClientFactory(name).ConnectAsync(deadline.Token);
        await using var accepted = await accepting;
        listener.Stop();
        var sending = client.Output.WriteAsync(new byte[] { 42 }, deadline.Token).AsTask();
        var read = await accepted.Input.ReadAsync(deadline.Token);
        read.Buffer.Length.ShouldBe(1);
        accepted.Input.AdvanceTo(read.Buffer.End);
        await sending;
    }

    [Fact]
    public async Task AcceptAsync_Cancelled_DoesNotPreventSubsequentAccept()
    {
        string name = "kable_cancel_" + Guid.NewGuid().ToString("N");
        await using var listener = new IpcNamedPipeServerListener(name);
        using var cancelled = new CancellationTokenSource();
        var first = listener.AcceptAsync(cancelled.Token).AsTask();
        cancelled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => first);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var second = listener.AcceptAsync(deadline.Token).AsTask();
        await using var client = await new IpcNamedPipeClientFactory(name).ConnectAsync(deadline.Token);
        await using var server = await second;
    }

    [Fact]
    public async Task MultiAccountOptIn_Overload_ConnectsAndTransfersData()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string name = "kable_acl_optin_" + Guid.NewGuid().ToString("N");
        await using var listener = new IpcNamedPipeServerListener(name, currentUserOnly: false);
        var accept = listener.AcceptAsync(deadline.Token).AsTask();
        await using var client = await new IpcNamedPipeClientFactory(name, ".", 5000, currentUserOnly: false).ConnectAsync(deadline.Token);
        await using var server = await accept;

        var sending = client.Output.WriteAsync(new byte[] { 7, 8 }, deadline.Token).AsTask();
        var read = await server.Input.ReadAsync(deadline.Token);
        read.Buffer.Length.ShouldBe(2);
        server.Input.AdvanceTo(read.Buffer.End);
        await sending;
    }
}
