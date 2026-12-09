namespace Kable.Transport.Ipc.Tests;

using Kable.Transport.Ipc;
using Xunit;

public sealed class LifetimeRegressionTests
{
    [Fact]
    public async Task ConcurrentDisposeCallsShareCompletion()
    {
        var stream = new DelayedDisposeStream();
        var context = new IpcNamedPipeConnectionContext(stream, "test");
        var first = context.DisposeAsync().AsTask();
        await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = context.DisposeAsync().AsTask();
        Assert.False(second.IsCompleted);
        stream.Finish.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class DelayedDisposeStream : MemoryStream
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask DisposeAsync()
        {
            Started.TrySetResult();
            await Finish.Task;
            await base.DisposeAsync();
        }
    }

    [Fact]
    public async Task AbortDoesNotSkipDisposeCleanup()
    {
        var context = new IpcNamedPipeConnectionContext(new MemoryStream(), "test");
        context.Abort("test");
        await context.DisposeAsync();
        await context.DisposeAsync();
        Assert.True(context.ConnectionClosed.IsCancellationRequested);
        context.Abort("after dispose");
    }

    [Fact]
    public async Task LeaveOpenKeepsStreamAliveOnPipeCompletionAndDisposesOnceOnContextDispose()
    {
        var stream = new TrackingDisposeStream();
        var context = new IpcNamedPipeConnectionContext(stream, "test");

        await context.Input.CompleteAsync();
        await context.Output.CompleteAsync();
        Assert.Equal(0, stream.AsyncDisposeCount);
        Assert.True(stream.CanRead);

        context.Abort("test");
        await Task.WhenAll(context.DisposeAsync().AsTask(), context.DisposeAsync().AsTask());
        Assert.Equal(1, stream.AsyncDisposeCount);
        Assert.True(context.ConnectionClosed.IsCancellationRequested);
        Assert.Throws<InvalidOperationException>(() => context.Output.GetMemory(1));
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
    public async Task StopOnlyClosesPendingAcceptNotTransferredConnection()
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
        Assert.Equal(1, read.Buffer.Length);
        accepted.Input.AdvanceTo(read.Buffer.End);
        await sending;
    }

    [Fact]
    public async Task CancelledAcceptDoesNotPreventSubsequentAccept()
    {
        string name = "kable_cancel_" + Guid.NewGuid().ToString("N");
        await using var listener = new IpcNamedPipeServerListener(name);
        using var cancelled = new CancellationTokenSource();
        var first = listener.AcceptAsync(cancelled.Token).AsTask();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var second = listener.AcceptAsync(deadline.Token).AsTask();
        await using var client = await new IpcNamedPipeClientFactory(name).ConnectAsync(deadline.Token);
        await using var server = await second;
    }

    [Fact]
    public async Task MultiAccountOptInOverload_ConnectsAndTransfersData()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string name = "kable_acl_optin_" + Guid.NewGuid().ToString("N");
        await using var listener = new IpcNamedPipeServerListener(name, currentUserOnly: false);
        var accept = listener.AcceptAsync(deadline.Token).AsTask();
        await using var client = await new IpcNamedPipeClientFactory(name, ".", 5000, currentUserOnly: false).ConnectAsync(deadline.Token);
        await using var server = await accept;

        var sending = client.Output.WriteAsync(new byte[] { 7, 8 }, deadline.Token).AsTask();
        var read = await server.Input.ReadAsync(deadline.Token);
        Assert.Equal(2, read.Buffer.Length);
        server.Input.AdvanceTo(read.Buffer.End);
        await sending;
    }
}
