namespace Kable.Melsec.Tests;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Melsec.Protocol;
using Kable.Observability;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class MelsecClientLifecycleTests
{
    [Fact]
    public async Task ConnectStartDisconnectDispose_ManageLifecycleAndFactory()
    {
        var created = new List<FakeMelsecSession>();
        await using var client = new MelsecPlcClient(
            () =>
            {
                var session = new FakeMelsecSession();
                created.Add(session);
                return session;
            },
            new MelsecOptions());

        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<DeviceDisconnectedException>(() => client.ReadWordsAsync(MelsecDeviceCode.D, 0, 1));

        await client.StartAsync();
        Assert.Single(created);
        Assert.True(client.IsConnected);

        await client.DisconnectAsync();
        Assert.False(client.IsConnected);
        Assert.Equal(1, created[0].StopCount);
        Assert.Equal(1, created[0].DisposeCount);

        await client.ConnectAsync();
        Assert.Equal(2, created.Count);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task PlcEndCodeError_ThrowsMelsecExceptionWithEndCode()
    {
        var session = new FakeMelsecSession
        {
            NextResponse = Slmp3EFrame.CreateResponse(0xC059, ReadOnlyMemory<byte>.Empty)
        };
        await using var client = new MelsecPlcClient(session, new MelsecOptions());
        await client.ConnectAsync();

        var readEx = await Assert.ThrowsAsync<MelsecException>(() => client.ReadWordsAsync(MelsecDeviceCode.D, 100, 1));
        Assert.Equal((ushort)0xC059, readEx.EndCode);

        var writeEx = await Assert.ThrowsAsync<MelsecException>(() => client.WriteWordsAsync(MelsecDeviceCode.D, 100, [1]));
        Assert.Equal((ushort)0xC059, writeEx.EndCode);
    }

    [Fact]
    public async Task WriteWords_NonEmptyAckData_ThrowsMelsecException()
    {
        var session = new FakeMelsecSession
        {
            NextResponse = Slmp3EFrame.CreateResponse(0, new byte[] { 0x01, 0x02 })
        };
        await using var client = new MelsecPlcClient(session, new MelsecOptions());
        await client.ConnectAsync();

        var ex = await Assert.ThrowsAsync<MelsecException>(() => client.WriteWordsAsync(MelsecDeviceCode.D, 100, [1]));
        Assert.Null(ex.EndCode);
    }

    [Fact]
    public async Task OptionsOnlyConstructor_AndDiRegistration_CreateClients()
    {
        await using var direct = new MelsecPlcClient(new MelsecOptions { Host = "127.0.0.1", Port = 5000 });
        Assert.False(direct.IsConnected);

        var services = new FakeServiceCollection();
        services.AddKableMelsec(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = 5001;
            o.NetworkNo = 1;
            o.PcNo = 2;
        });

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IMelsecPlcClient));
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        Assert.NotNull(descriptor.ImplementationFactory);
    }

    private sealed class FakeServiceCollection : List<ServiceDescriptor>, IServiceCollection
    {
    }

    private sealed class FakeMelsecSession : IDeviceSession<Slmp3EFrame>
    {
        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Slmp3EFrame? NextResponse { get; set; }
        public IAsyncEnumerable<Slmp3EFrame> Stream => EmptyStreamAsync();

        public ValueTask StartAsync(CancellationToken ct = default)
        {
            IsConnected = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask StopAsync()
        {
            StopCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask SendAsync(Slmp3EFrame message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(Slmp3EFrame urgentMessage) => ValueTask.CompletedTask;

        public ValueTask<TResponse> RequestAsync<TResponse>(Slmp3EFrame request, TimeSpan timeout, CancellationToken ct = default)
        {
            var rsp = NextResponse ?? Slmp3EFrame.CreateResponse(0, ReadOnlyMemory<byte>.Empty);
            return ValueTask.FromResult((TResponse)(object)rsp);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        private static async IAsyncEnumerable<Slmp3EFrame> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
