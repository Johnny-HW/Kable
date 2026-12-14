namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Observability;
using Kable.S7.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class S7CpuAndConcurrencyTests
{
    [Theory]
    [InlineData(S7CpuType.S7_300, 0, 2, S7ConnectionType.Pg, null, null, (ushort)0x0100, (ushort)0x0102, (ushort)480)]
    [InlineData(S7CpuType.S7_400, 0, 3, S7ConnectionType.Pg, null, null, (ushort)0x0100, (ushort)0x0103, (ushort)480)]
    [InlineData(S7CpuType.S7_1200, 0, 1, S7ConnectionType.Pg, null, null, (ushort)0x0100, (ushort)0x0101, (ushort)240)]
    [InlineData(S7CpuType.S7_1500, 0, 1, S7ConnectionType.Pg, null, null, (ushort)0x0100, (ushort)0x0101, (ushort)960)]
    [InlineData(S7CpuType.S7_200Smart, 0, 0, S7ConnectionType.Basic, (ushort)0x1000, (ushort)0x1001, (ushort)0x1000, (ushort)0x1001, (ushort)240)]
    [InlineData(S7CpuType.Logo8, 0, 0, S7ConnectionType.Basic, (ushort)0x0200, (ushort)0x0200, (ushort)0x0200, (ushort)0x0200, (ushort)240)]
    public async Task ForCpu_AllCpuFamilies_ConfiguresExpectedRackSlotTsapAndConnects(
        S7CpuType cpu,
        int expectedRack,
        int expectedSlot,
        S7ConnectionType expectedConnType,
        ushort? expectedLocalTsapOption,
        ushort? expectedRemoteTsapOption,
        ushort expectedWireLocalTsap,
        ushort expectedWireRemoteTsap,
        ushort expectedPduSize)
    {
        await using var server = new MockS7Server { ServerMaxPduSize = 1024 };
        var options = S7Options.ForCpu(cpu, "127.0.0.1", port: server.Port);

        options.Host.ShouldBe("127.0.0.1");
        options.Port.ShouldBe(server.Port);
        options.Rack.ShouldBe(expectedRack);
        options.Slot.ShouldBe(expectedSlot);
        options.ConnectionType.ShouldBe(expectedConnType);
        options.LocalTsap.ShouldBe(expectedLocalTsapOption);
        options.RemoteTsap.ShouldBe(expectedRemoteTsapOption);
        options.PduSize.ShouldBe(expectedPduSize);

        await using var client = new S7Client(options);
        await client.ConnectAsync();

        server.LastLocalTsap.ShouldBe(expectedWireLocalTsap);
        server.LastRemoteTsap.ShouldBe(expectedWireRemoteTsap);
        client.NegotiatedPduSize.ShouldBe(expectedPduSize);
    }

    [Fact]
    public void ForCpu_InvalidArguments_ThrowExpectedExceptions()
    {
        Should.Throw<ArgumentException>(() => S7Options.ForCpu(S7CpuType.S7_1500, " "));
        Should.Throw<ArgumentOutOfRangeException>(() => S7Options.ForCpu((S7CpuType)999, "127.0.0.1"));
    }

    [Fact]
    public async Task MaxAmqCalling_ConcurrentRequests_EnforcesSemaphoreConcurrencyGate()
    {
        var session = new ConcurrentTrackingS7Session(negotiatedMaxAmqCalling: 2);
        await using var client = new S7Client(session, new S7Options { MaxAmqCalling = 8 });
        await client.ConnectAsync();

        client.NegotiatedMaxAmqCalling.ShouldBe((ushort)2);

        Task<byte[]>[] tasks = Enumerable.Range(0, 8)
            .Select(i => client.ReadBytesAsync(S7Area.DataBlock, 1, i * 2, 2))
            .ToArray();

        byte[][] results = await Task.WhenAll(tasks);
        results.Length.ShouldBe(8);
        session.TotalReadRequests.ShouldBe(8);
        session.MaxObservedConcurrentReads.ShouldBeInRange(1, 2);
        session.MaxObservedConcurrentReads.ShouldBe(2);
    }

    [Fact]
    public async Task MaxAmqCalling_ZeroNegotiatedByServer_ClampsGateToOne()
    {
        var session = new ConcurrentTrackingS7Session(negotiatedMaxAmqCalling: 0);
        await using var client = new S7Client(session, new S7Options { MaxAmqCalling = 4 });
        await client.ConnectAsync();

        client.NegotiatedMaxAmqCalling.ShouldBe((ushort)1);

        Task<byte[]>[] tasks = Enumerable.Range(0, 4)
            .Select(i => client.ReadBytesAsync(S7Area.DataBlock, 1, i, 1))
            .ToArray();

        await Task.WhenAll(tasks);
        session.MaxObservedConcurrentReads.ShouldBe(1);
    }

    private sealed class ConcurrentTrackingS7Session : IDeviceSession<S7Frame>
    {
        private readonly ushort _negotiatedMaxAmqCalling;
        private int _inFlightReads;
        private int _maxConcurrentReads;
        private int _totalReads;

        public ConcurrentTrackingS7Session(ushort negotiatedMaxAmqCalling)
        {
            _negotiatedMaxAmqCalling = negotiatedMaxAmqCalling;
        }

        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public IAsyncEnumerable<S7Frame> Stream => EmptyStreamAsync();
        public int MaxObservedConcurrentReads => Volatile.Read(ref _maxConcurrentReads);
        public int TotalReadRequests => Volatile.Read(ref _totalReads);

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
            {
                return (TResponse)(object)S7PduBuilder.BuildCotpConnectionConfirm(1, 2, 0x0100, 0x0102);
            }

            (ushort pduRef, byte fn, ushort count) = ParseRequestHeader(request.S7Pdu.Span);
            if (fn == (byte)S7Function.SetupComm)
            {
                byte[] setupParam = new byte[8];
                setupParam[0] = (byte)S7Function.SetupComm;
                BinaryPrimitives.WriteUInt16BigEndian(setupParam.AsSpan(2, 2), _negotiatedMaxAmqCalling);
                BinaryPrimitives.WriteUInt16BigEndian(setupParam.AsSpan(4, 2), 1);
                BinaryPrimitives.WriteUInt16BigEndian(setupParam.AsSpan(6, 2), 480);
                return (TResponse)(object)BuildAckData(pduRef, setupParam, []);
            }

            int active = Interlocked.Increment(ref _inFlightReads);
            Interlocked.Increment(ref _totalReads);
            UpdateMax(active);
            try
            {
                await Task.Delay(35, ct);
                byte[] data = new byte[4 + count];
                data[0] = (byte)S7ReturnCode.Success;
                data[1] = (byte)S7DataTransportSize.ByteWordDWord;
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2, 2), (ushort)(count * 8));
                return (TResponse)(object)BuildAckData(pduRef, [(byte)S7Function.ReadVar, 0x01], data);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlightReads);
            }
        }

        private static (ushort PduRef, byte Function, ushort Count) ParseRequestHeader(ReadOnlySpan<byte> pdu)
        {
            ushort pduRef = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(4, 2));
            byte fn = pdu[S7ProtocolConstants.S7JobHeaderSize];
            ushort count = fn == (byte)S7Function.ReadVar
                ? BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(S7ProtocolConstants.S7JobHeaderSize + 6, 2))
                : (ushort)0;
            return (pduRef, fn, count);
        }

        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        private void UpdateMax(int current)
        {
            while (true)
            {
                int prev = Volatile.Read(ref _maxConcurrentReads);
                if (current <= prev)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _maxConcurrentReads, current, prev) == prev)
                {
                    return;
                }
            }
        }

        private static S7Frame BuildAckData(ushort pduRef, ReadOnlySpan<byte> param, ReadOnlySpan<byte> data)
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

        private static async IAsyncEnumerable<S7Frame> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
