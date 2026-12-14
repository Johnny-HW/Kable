namespace Kable.Modbus.Tests.Devices;

using Common.Testing.Traits;
using Kable.Modbus.Devices;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusRegistryLifetimeTests
{
    [Fact]
    public async Task DisposeAsync_CleanupFailure_DisposesOtherDevicesAndRejectsReentrancy()
    {
        ModbusDeviceRegistry? registry = null;
        int cleaned = 0;
        var first = new LifetimeMaster(() =>
        {
            Should.Throw<ObjectDisposedException>(() => registry!.Get("second"));
            throw new IOException("injected cleanup failure");
        });
        var second = new LifetimeMaster(() =>
        {
            cleaned++;
            return default;
        });
        registry = new ModbusDeviceRegistry(new[]
        {
            new ModbusDeviceRegistration("first", () => first),
            new ModbusDeviceRegistration("second", () => second)
        });
        registry.Get("first");
        registry.Get("second");
        await Should.ThrowAsync<AggregateException>(() => registry.DisposeAsync().AsTask());
        cleaned.ShouldBe(1);
    }

    private sealed class LifetimeMaster(Func<ValueTask> dispose) : IModbusCoilMaster
    {
        public bool IsConnected { get; private set; }
        public byte DefaultUnitId { get; set; }
        public TimeSpan DefaultTimeout { get; set; }
        public Task ConnectAsync(CancellationToken ct = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task DisconnectAsync(CancellationToken ct = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }
        public Task StartAsync(CancellationToken ct = default) => ConnectAsync(ct);
        public ValueTask DisposeAsync() => dispose();
        public Task<bool[]> ReadCoilsAsync(ushort a, ushort c, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool[]> ReadDiscreteInputsAsync(ushort a, ushort c, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ushort[]> ReadInputRegistersAsync(ushort a, ushort c, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ushort[]> ReadHoldingRegistersAsync(ushort a, ushort c, byte? u = null, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task WriteMultipleCoilsAsync(ushort a, bool[] v, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteSingleCoilAsync(ushort a, bool v, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteSingleRegisterAsync(ushort a, ushort v, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteMultipleRegistersAsync(ushort a, ushort[] v, byte? u = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
