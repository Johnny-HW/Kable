namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Observability;
using Kable.S7.Protocol;
using Xunit;

public sealed class S7ClientLifecycleTests
{
    [Fact]
    public async Task ConnectAsync_ConcurrentWithDisposeAsync_SerializesViaLifecycleGate()
    {
        var session = new FakeS7Session();
        var startEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStartAsync = async ct =>
        {
            startEntered.TrySetResult();
            await releaseStart.Task.WaitAsync(ct);
        };

        var client = new S7Client(session, new S7Options());
        var connectTask = client.ConnectAsync();
        await startEntered.Task;

        var disposeTask = client.DisposeAsync().AsTask();
        await Task.Delay(40);

        Assert.False(disposeTask.IsCompleted);
        Assert.Equal(0, session.DisposeCount);

        releaseStart.TrySetResult();
        await connectTask;
        await disposeTask;

        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task DisposeAsync_ConcurrentCalls_AwaitSameDisposalAndDisposeOnce()
    {
        var session = new FakeS7Session();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            stopEntered.TrySetResult();
            await releaseStop.Task;
        };

        var client = new S7Client(session, new S7Options());
        var dispose1 = client.DisposeAsync().AsTask();
        await stopEntered.Task;

        var dispose2 = client.DisposeAsync().AsTask();
        await Task.Delay(40);
        Assert.False(dispose2.IsCompleted);

        releaseStop.TrySetResult();
        await Task.WhenAll(dispose1, dispose2);

        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task ConnectAndDisconnect_QueuedBehindGateWhenDisposed_CheckDisposedAfterGate()
    {
        var session = new FakeS7Session();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            if (stopEntered.TrySetResult())
            {
                await releaseStop.Task;
            }
        };

        var client = new S7Client(session, new S7Options());
        var initialDisconnect = client.DisconnectAsync();
        await stopEntered.Task;

        var queuedConnect = client.ConnectAsync();
        var queuedDisconnect = client.DisconnectAsync();
        await Task.Delay(30);

        var disposeTask = client.DisposeAsync().AsTask();
        releaseStop.TrySetResult();

        await initialDisconnect;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => queuedConnect);
        await queuedDisconnect;
        await disposeTask;

        Assert.Equal(1, session.DisposeCount);
    }

    private sealed class FakeS7Session : IDeviceSession<S7Frame>
    {
        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Func<CancellationToken, Task>? OnStartAsync { get; set; }
        public Func<Task>? OnStopAsync { get; set; }

        public IAsyncEnumerable<S7Frame> Stream => EmptyStreamAsync();

        public async ValueTask StartAsync(CancellationToken ct = default)
        {
            if (OnStartAsync != null)
            {
                await OnStartAsync(ct);
            }

            IsConnected = true;
        }

        public async ValueTask StopAsync()
        {
            StopCount++;
            IsConnected = false;
            if (OnStopAsync != null)
            {
                await OnStopAsync();
            }
        }

        public ValueTask SendAsync(S7Frame message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(S7Frame urgentMessage) => ValueTask.CompletedTask;

        public ValueTask<TResponse> RequestAsync<TResponse>(S7Frame request, TimeSpan timeout, CancellationToken ct = default)
        {
            if (request.CotpPduType == S7ProtocolConstants.CotpConnectionRequest)
            {
                var cc = S7PduBuilder.BuildCotpConnectionConfirm(1, 2, 0x0100, 0x0102);
                return ValueTask.FromResult((TResponse)(object)cc);
            }

            ushort pduRef = BinaryPrimitives.ReadUInt16BigEndian(request.S7Pdu.Span.Slice(4, 2));
            byte[] param = new byte[8];
            param[0] = (byte)S7Function.SetupComm;
            BinaryPrimitives.WriteUInt16BigEndian(param.AsSpan(2, 2), 1);
            BinaryPrimitives.WriteUInt16BigEndian(param.AsSpan(4, 2), 1);
            BinaryPrimitives.WriteUInt16BigEndian(param.AsSpan(6, 2), 480);

            byte[] pdu = new byte[S7ProtocolConstants.S7AckDataHeaderSize + param.Length];
            pdu[0] = S7ProtocolConstants.S7Magic;
            pdu[1] = (byte)S7Rosctr.AckData;
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), pduRef);
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6, 2), (ushort)param.Length);
            param.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize));

            return ValueTask.FromResult((TResponse)(object)S7Frame.CreateCotpData(pdu));
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        public void Dispose() => DisposeCount++;

        private static async IAsyncEnumerable<S7Frame> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
