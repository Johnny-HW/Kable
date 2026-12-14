namespace Kable.Modbus.Tests.Devices;

using Common.Testing.Traits;
using Kable.Modbus.Devices;
using Kable.Modbus.Tests.Coils;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusDeviceRegistryTests
{
    [Fact]
    public async Task Get_NamedDevices_AreIndependentAndLazy()
    {
        int created = 0;
        await using var registry = new ModbusDeviceRegistry(new[]
        {
            new ModbusDeviceRegistration("plc", () => { created++; return Master(10); }),
            new ModbusDeviceRegistration("sensor", () => { created++; return Master(20); })
        });
        created.ShouldBe(0);
        registry.Get("plc").ShouldBeSameAs(registry.Get("plc"));
        registry.Get("plc").ShouldNotBeSameAs(registry.Get("sensor"));
        created.ShouldBe(2);
        (await registry.Get("plc").ReadHoldingRegistersAsync(0, 1)).ShouldBe(new ushort[] { 10 });
        (await registry.Get("sensor").ReadHoldingRegistersAsync(0, 1)).ShouldBe(new ushort[] { 20 });
        Should.Throw<KeyNotFoundException>(() => registry.Get("missing"));
        await registry.DisposeAsync();
        Should.Throw<ObjectDisposedException>(() => registry.Get("plc"));
    }

    [Fact]
    public void Constructor_DuplicateNames_ThrowsArgumentException()
    {
        Should.Throw<ArgumentException>(() => new ModbusDeviceRegistry(new[]
        {
            new ModbusDeviceRegistration("same", () => Master(1)),
            new ModbusDeviceRegistration("same", () => Master(2))
        }));
    }

    private static ModbusTcpMaster Master(byte value) => new(new ReplySession(r =>
        new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 2, 0, value })), new ModbusTcpOptions());
}
