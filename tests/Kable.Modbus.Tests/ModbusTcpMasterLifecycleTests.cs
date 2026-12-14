namespace Kable.Modbus.Tests;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Modbus.Messages;
using Kable.Observability;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusTcpMasterLifecycleTests
{
    [Fact]
    public async Task Lifecycle_ConnectStartDisconnectDispose_ManagesFactoryAndState()
    {
        var created = new List<FakeModbusSession>();
        await using var master = new ModbusTcpMaster(
            () =>
            {
                var session = new FakeModbusSession();
                created.Add(session);
                return session;
            },
            new ModbusTcpOptions());

        master.IsConnected.ShouldBeFalse();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => master.ReadHoldingRegistersAsync(0, 1));

        await master.StartAsync();
        created.ShouldHaveSingleItem();
        master.IsConnected.ShouldBeTrue();

        await master.DisconnectAsync();
        master.IsConnected.ShouldBeFalse();
        created[0].StopCount.ShouldBe(1);
        created[0].DisposeCount.ShouldBe(1);

        await master.ConnectAsync();
        created.Count.ShouldBe(2);
        master.IsConnected.ShouldBeTrue();
    }

    [Fact]
    public async Task OptionsOnlyConstructor_AndDiRegistration_CreateMasters()
    {
        await using var direct = new ModbusTcpMaster(new ModbusTcpOptions { Host = "127.0.0.1", Port = 502 });
        direct.IsConnected.ShouldBeFalse();

        var services = new FakeServiceCollection();
        services.AddKableModbusTcp(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = 5020;
            o.DefaultUnitId = 7;
        });

        services.ShouldContain(d => d.ServiceType == typeof(IModbusCoilMaster) && d.Lifetime == ServiceLifetime.Singleton);
        services.ShouldContain(d => d.ServiceType == typeof(IModbusMaster) && d.Lifetime == ServiceLifetime.Singleton);
    }

    private sealed class FakeServiceCollection : List<ServiceDescriptor>, IServiceCollection
    {
    }

    [Fact]
    public async Task DisposeAsync_ConcurrentDisconnectAndDispose_NeverThrowsObjectDisposed()
    {
        var session = new FakeModbusSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            if (stopEntered.TrySetResult())
            {
                await releaseStop.Task;
            }
        };

        var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var firstDisconnect = master.DisconnectAsync();
        await stopEntered.Task;

        var queuedConnect = master.ConnectAsync();
        var queuedDisconnect = master.DisconnectAsync();
        await Task.Yield();

        var disposeTask = master.DisposeAsync().AsTask();
        releaseStop.TrySetResult();

        await firstDisconnect;
        await Should.ThrowAsync<ObjectDisposedException>(() => queuedConnect);
        await queuedDisconnect;
        await disposeTask;

        session.DisposeCount.ShouldBe(1);
    }

    private sealed class FakeModbusSession : IDeviceSession<ModbusTcpMessage>
    {
        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Func<Task>? OnStopAsync { get; set; }
        public IAsyncEnumerable<ModbusTcpMessage> Stream => EmptyStreamAsync();

        public ValueTask StartAsync(CancellationToken ct = default)
        {
            IsConnected = true;
            return ValueTask.CompletedTask;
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

        public ValueTask SendAsync(ModbusTcpMessage message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(ModbusTcpMessage urgentMessage) => ValueTask.CompletedTask;

        public ValueTask<TResponse> RequestAsync<TResponse>(ModbusTcpMessage request, TimeSpan timeout, CancellationToken ct = default)
            => ValueTask.FromException<TResponse>(new NotSupportedException());

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        private static async IAsyncEnumerable<ModbusTcpMessage> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
