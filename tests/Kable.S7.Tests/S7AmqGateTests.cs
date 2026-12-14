namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Observability;
using Kable.S7.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class S7AmqGateTests
{
    [Fact]
    public async Task MaxAmqCalling_DisconnectWhileWaitersQueued_FailsQueuedRequestsImmediately()
    {
        var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new BlockingS7Session(firstEntered, releaseFirst.Task);
        await using var client = new S7Client(session, new S7Options { MaxAmqCalling = 1 });
        await client.ConnectAsync();

        Task<byte[]> inFlight = client.ReadBytesAsync(S7Area.DataBlock, 1, 0, 2, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Task<byte[]> queued1 = client.ReadBytesAsync(S7Area.DataBlock, 1, 2, 2, CancellationToken.None);
        Task<byte[]> queued2 = client.ReadBytesAsync(S7Area.DataBlock, 1, 4, 2, CancellationToken.None);
        Task<byte[]> queued3 = client.ReadBytesAsync(S7Area.DataBlock, 1, 6, 2, CancellationToken.None);

        await client.DisconnectAsync();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Should.ThrowAsync<DeviceDisconnectedException>(() => queued1.WaitAsync(deadline.Token));
        await Should.ThrowAsync<DeviceDisconnectedException>(() => queued2.WaitAsync(deadline.Token));
        await Should.ThrowAsync<DeviceDisconnectedException>(() => queued3.WaitAsync(deadline.Token));

        releaseFirst.TrySetResult(true);
        await inFlight.WaitAsync(deadline.Token);
    }

    [Fact]
    public async Task MaxAmqCalling_CanceledQueuedWaiter_ThrowsOperationCanceledWithoutLeakingPermit()
    {
        var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new BlockingS7Session(firstEntered, releaseFirst.Task);
        await using var client = new S7Client(session, new S7Options { MaxAmqCalling = 1 });
        await client.ConnectAsync();

        Task<byte[]> inFlight = client.ReadBytesAsync(S7Area.DataBlock, 1, 0, 2, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var cancelCts = new CancellationTokenSource();
        Task<byte[]> canceledQueued = client.ReadBytesAsync(S7Area.DataBlock, 1, 2, 2, cancelCts.Token);
        await cancelCts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => canceledQueued.WaitAsync(TimeSpan.FromSeconds(2)));

        releaseFirst.TrySetResult(true);
        byte[] firstBytes = await inFlight.WaitAsync(TimeSpan.FromSeconds(2));
        firstBytes.Length.ShouldBe(2);

        byte[] nextBytes = await client.ReadBytesAsync(S7Area.DataBlock, 1, 4, 2).WaitAsync(TimeSpan.FromSeconds(2));
        nextBytes.Length.ShouldBe(2);
    }

    private sealed class BlockingS7Session : IDeviceSession<S7Frame>
    {
        private readonly TaskCompletionSource<bool> _firstEntered;
        private readonly Task _releaseFirst;

        public BlockingS7Session(TaskCompletionSource<bool> firstEntered, Task releaseFirst)
        {
            _firstEntered = firstEntered;
            _releaseFirst = releaseFirst;
        }

        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public IAsyncEnumerable<S7Frame> Stream => EmptyAsync();

        public ValueTask StartAsync(CancellationToken ct = default)
        {
            IsConnected = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask StopAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask SendAsync(S7Frame message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(S7Frame urgentMessage) => ValueTask.CompletedTask;

        public async ValueTask<TResponse> RequestAsync<TResponse>(S7Frame request, TimeSpan timeout, CancellationToken ct = default)
        {
            if (request.CotpPduType == S7ProtocolConstants.CotpConnectionRequest)
                return (TResponse)(object)S7PduBuilder.BuildCotpConnectionConfirm(1, 2, 0x0100, 0x0102);

            ReadOnlySpan<byte> pdu = request.S7Pdu.Span;
            ushort pduRef = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(4, 2));
            byte fn = pdu[S7ProtocolConstants.S7JobHeaderSize];
            if (fn == (byte)S7Function.SetupComm)
            {
                byte[] setupParam = [(byte)S7Function.SetupComm, 0, 0, 1, 0, 1, 0x01, 0xE0];
                return (TResponse)(object)BuildAck(pduRef, setupParam, []);
            }

            _firstEntered.TrySetResult(true);
            await _releaseFirst;
            byte[] data = [(byte)S7ReturnCode.Success, (byte)S7DataTransportSize.ByteWordDWord, 0x00, 0x10, 0x11, 0x22];
            return (TResponse)(object)BuildAck(pduRef, [(byte)S7Function.ReadVar, 0x01], data);
        }

        public ValueTask DisposeAsync() => StopAsync();

        private static S7Frame BuildAck(ushort pduRef, ReadOnlySpan<byte> param, ReadOnlySpan<byte> data)
        {
            byte[] pdu = new byte[S7ProtocolConstants.S7AckDataHeaderSize + param.Length + data.Length];
            pdu[0] = S7ProtocolConstants.S7Magic;
            pdu[1] = (byte)S7Rosctr.AckData;
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), pduRef);
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6, 2), (ushort)param.Length);
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(8, 2), (ushort)data.Length);
            param.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize));
            data.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize + param.Length));
            return S7Frame.CreateCotpData(pdu);
        }

        private static async IAsyncEnumerable<S7Frame> EmptyAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
