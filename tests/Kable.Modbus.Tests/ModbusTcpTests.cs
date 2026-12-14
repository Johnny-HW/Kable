namespace Kable.Modbus.Tests;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Engine;
using Kable.Modbus;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Shouldly;
using Xunit;

internal sealed class MockDuplexPipeConnection : IConnectionContext
{
    public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
    public string EndpointDescription { get; } = "MockDuplexPipe";

    private readonly Pipe _inboundPipe = new();
    private readonly Pipe _outboundPipe = new();
    private readonly CancellationTokenSource _cts = new();

    public PipeReader Input => _inboundPipe.Reader;
    public PipeWriter Output => _outboundPipe.Writer;

    // Server-side endpoints
    public PipeWriter ServerWriter => _inboundPipe.Writer;
    public PipeReader ServerReader => _outboundPipe.Reader;

    public CancellationToken ConnectionClosed => _cts.Token;

    public void Abort(string reason) => _cts.Cancel();

    public ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _inboundPipe.Writer.Complete();
        _inboundPipe.Reader.Complete();
        _outboundPipe.Writer.Complete();
        _outboundPipe.Reader.Complete();
        _cts.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal sealed class MockConnectionFactory : IConnectionFactory
{
    public MockDuplexPipeConnection Connection { get; } = new();

    public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        return ValueTask.FromResult<IConnectionContext>(Connection);
    }
}

[Trait(TestCategories.Category, TestCategories.Unit)]
public class ModbusTcpTests
{
    [Fact]
    public void ModbusTcpCodec_EncodeAndDecode_PreservesMBAPAndPDU()
    {
        var codec = new ModbusTcpCodec();
        var bufferWriter = new ArrayBufferWriter<byte>();

        ushort transId = 0x1234;
        byte unitId = 0x01;
        var request = ModbusTcpMessage.CreateReadRegisters(transId, unitId, 0x03, startAddress: 100, quantity: 10);

        codec.Encode(request, bufferWriter);

        var seq = new ReadOnlySequence<byte>(bufferWriter.WrittenMemory);
        bool decoded = codec.TryDecode(ref seq, out var parsed);

        decoded.ShouldBeTrue();
        parsed.ShouldNotBeNull();
        parsed.TransactionId.ShouldBe(transId);
        parsed.UnitId.ShouldBe(unitId);
        parsed.FunctionCode.ShouldBe((byte)0x03);
        parsed.Payload.Length.ShouldBe(4);

        ushort parsedAddr = BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(0, 2));
        ushort parsedQty = BinaryPrimitives.ReadUInt16BigEndian(parsed.Payload.Span.Slice(2, 2));
        parsedAddr.ShouldBe((ushort)100);
        parsedQty.ShouldBe((ushort)10);
    }

    [Theory]
    [InlineData((ushort)0x0001, (ushort)0x0000, (byte)0x01, (byte)0x03, new byte[] { 0x00, 0x64, 0x00, 0x0A })]
    [InlineData((ushort)0xABCD, (ushort)0x0000, (byte)0xFF, (byte)0x10, new byte[] { 0x00, 0x01, 0x00, 0x01, 0x02, 0x12, 0x34 })]
    public void ModbusTcpMessage_ToRawBytes_WritesGeneratedMbapHeaderAndRoundTrips(
        ushort transId,
        ushort protocolId,
        byte unitId,
        byte functionCode,
        byte[] payload)
    {
        var msg = new ModbusTcpMessage(transId, unitId, functionCode, payload, protocolId);
        ReadOnlyMemory<byte> raw = msg.ToRawBytes();

        raw.Length.ShouldBe(8 + payload.Length);
        var span = raw.Span;
        BinaryPrimitives.ReadUInt16BigEndian(span.Slice(0, 2)).ShouldBe(transId);
        BinaryPrimitives.ReadUInt16BigEndian(span.Slice(2, 2)).ShouldBe(protocolId);
        BinaryPrimitives.ReadUInt16BigEndian(span.Slice(4, 2)).ShouldBe((ushort)(2 + payload.Length));
        span[6].ShouldBe(unitId);
        span[7].ShouldBe(functionCode);
        span.Slice(8).ToArray().ShouldBe(payload);

        var codec = new ModbusTcpCodec();
        var seq = new ReadOnlySequence<byte>(raw);
        codec.TryDecode(ref seq, out var decoded).ShouldBeTrue();
        decoded.ShouldNotBeNull();
        decoded.TransactionId.ShouldBe(transId);
        decoded.ProtocolId.ShouldBe(protocolId);
        decoded.UnitId.ShouldBe(unitId);
        decoded.FunctionCode.ShouldBe(functionCode);
        decoded.Payload.ToArray().ShouldBe(payload);
    }

    [Fact]
    public async Task ModbusTcpMaster_ConcurrentRequests_CorrelatesResponsesByTransactionId()
    {
        var factory = new MockConnectionFactory();
        var codec = new ModbusTcpCodec();
        var session = new KableSession<ModbusTcpMessage>(factory, codec);
        await session.StartAsync();

        var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var mockConn = factory.Connection;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 가상 Modbus-TCP 슬레이브 장비 시뮬레이션 태스크
        // 요청 순서와 상관없이 수신된 요청의 Transaction ID를 그대로 달아서 응답
        var serverTask = Task.Run(async () =>
        {
            var serverCodec = new ModbusTcpCodec();
            while (!cts.IsCancellationRequested)
            {
                var readResult = await mockConn.ServerReader.ReadAsync(cts.Token);
                var buffer = readResult.Buffer;

                if (buffer.IsEmpty && readResult.IsCompleted) break;

                while (serverCodec.TryDecode(ref buffer, out var request))
                {
                    // FC03 요청에 대한 가상 레지스터 응답 (2개 레지스터: Val1 = TransId, Val2 = 42)
                    byte[] respPayload = new byte[5];
                    respPayload[0] = 4; // byte count
                    BinaryPrimitives.WriteUInt16BigEndian(respPayload.AsSpan(1, 2), request.TransactionId);
                    BinaryPrimitives.WriteUInt16BigEndian(respPayload.AsSpan(3, 2), 42);

                    var response = new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, respPayload);
                    serverCodec.Encode(response, mockConn.ServerWriter);
                    await mockConn.ServerWriter.FlushAsync(cts.Token);
                }

                mockConn.ServerReader.AdvanceTo(buffer.Start, buffer.End);
            }
        }, cts.Token);

        // 5개의 동시 비동기 요청 발행 (Pipelining 동시성 검증)
        var tasks = new List<Task<ushort[]>>();
        for (int i = 0; i < 5; i++)
        {
            tasks.Add(master.ReadHoldingRegistersAsync(startAddress: (ushort)(i * 10), count: 2, ct: cts.Token));
        }

        var results = await Task.WhenAll(tasks);

        // 각 호출자가 자신의 Transaction ID에 일치하는 응답 데이터를 정확히 수신했는지 확인
        results.Length.ShouldBe(5);
        foreach (var regArray in results)
        {
            regArray.Length.ShouldBe(2);
            regArray[1].ShouldBe((ushort)42); // Val2
        }

        cts.Cancel();
        await master.DisposeAsync();
    }
}
