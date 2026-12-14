namespace Kable.Melsec.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Melsec.Protocol;
using Kable.Observability;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class MelsecClientLifecycleTests
{
    [Fact]
    public async Task ConnectStartDisconnectDispose_LifecycleCalls_ManageFactoryAndState()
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

        client.IsConnected.ShouldBeFalse();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => client.ReadWordsAsync(MelsecDeviceCode.D, 0, 1));

        await client.StartAsync();
        created.ShouldHaveSingleItem();
        client.IsConnected.ShouldBeTrue();

        await client.DisconnectAsync();
        client.IsConnected.ShouldBeFalse();
        created[0].StopCount.ShouldBe(1);
        created[0].DisposeCount.ShouldBe(1);

        await client.ConnectAsync();
        created.Count.ShouldBe(2);
        client.IsConnected.ShouldBeTrue();
    }

    [Fact]
    public async Task ReadAndWriteWords_PlcEndCodeError_ThrowsMelsecExceptionWithEndCode()
    {
        var session = new FakeMelsecSession
        {
            NextResponse = Slmp3EFrame.CreateResponse(0xC059, ReadOnlyMemory<byte>.Empty)
        };
        await using var client = new MelsecPlcClient(session, new MelsecOptions());
        await client.ConnectAsync();

        var readEx = await Should.ThrowAsync<MelsecException>(() => client.ReadWordsAsync(MelsecDeviceCode.D, 100, 1));
        readEx.EndCode.ShouldBe((ushort)0xC059);

        var writeEx = await Should.ThrowAsync<MelsecException>(() => client.WriteWordsAsync(MelsecDeviceCode.D, 100, [1]));
        writeEx.EndCode.ShouldBe((ushort)0xC059);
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

        var ex = await Should.ThrowAsync<MelsecException>(() => client.WriteWordsAsync(MelsecDeviceCode.D, 100, [1]));
        ex.EndCode.ShouldBeNull();
    }

    [Fact]
    public async Task OptionsOnlyConstructor_AndDiRegistration_CreateClients()
    {
        await using var direct = new MelsecPlcClient(new MelsecOptions { Host = "127.0.0.1", Port = 5000 });
        direct.IsConnected.ShouldBeFalse();

        var services = new FakeServiceCollection();
        services.AddKableMelsec(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = 5001;
            o.NetworkNo = 1;
            o.PcNo = 2;
        });

        var descriptor = services.Where(d => d.ServiceType == typeof(IMelsecPlcClient)).ShouldHaveSingleItem();
        descriptor.Lifetime.ShouldBe(ServiceLifetime.Singleton);
        descriptor.ImplementationFactory.ShouldNotBeNull();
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
