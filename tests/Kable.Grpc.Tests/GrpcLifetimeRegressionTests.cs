namespace Kable.Grpc.Tests;

using Common.Testing.Traits;
using global::Grpc.Core;
using Kable.Grpc.Protos;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GrpcLifetimeRegressionTests
{
    [Fact]
    public async Task DisposeAsync_ConcurrentCalls_WaitForSamePumpShutdown()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new WaitingReader { Release = release };
        var context = new GrpcConnectionContext(reader, new Sink(), "test");
        context.Abort("test");
        var first = context.DisposeAsync().AsTask();
        var second = context.DisposeAsync().AsTask();
        second.IsCompleted.ShouldBeFalse();
        release.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        reader.Exited.ShouldBeTrue();
    }

    [Fact]
    public async Task AbortThenDispose_ActiveReader_AwaitsPumpsAndDisposesTokenSource()
    {
        var reader = new WaitingReader();
        var context = new GrpcConnectionContext(reader, new Sink(), "test");
        context.Abort("test");
        await context.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        reader.Exited.ShouldBeTrue();
        Should.Throw<ObjectDisposedException>(() => context.ConnectionClosed);
        context.Abort("again");
        await context.DisposeAsync();
    }

    private sealed class WaitingReader : IAsyncStreamReader<KablePacket>
    {
        public KablePacket Current => new();
        public bool Exited;
        public TaskCompletionSource? Release { get; init; }
        public async Task<bool> MoveNext(CancellationToken ct)
        {
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var _ = ct.Register(() => cancelled.TrySetCanceled(ct));
            try
            {
                await cancelled.Task;
                return false;
            }
            finally
            {
                if (Release != null)
                {
                    await Release.Task;
                }
                Exited = true;
            }
        }
    }

    private sealed class Sink : IServerStreamWriter<KablePacket>
    {
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(KablePacket message) => Task.CompletedTask;
    }
}
