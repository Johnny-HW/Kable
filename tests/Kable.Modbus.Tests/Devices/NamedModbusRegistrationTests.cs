namespace Kable.Modbus.Tests.Devices;

using Common.Testing.Traits;
using Kable.Modbus.Devices;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class NamedModbusRegistrationTests
{
    [Fact]
    public async Task AddKableModbusDevices_MixedTcpAndRtu_HaveIndependentSettings()
    {
        var services = new ServiceCollection();
        services.AddKableModbusTcpDevice("plc", options =>
        {
            options.DefaultUnitId = 10;
            options.Timeout = TimeSpan.FromSeconds(1);
        });
        services.AddKableModbusRtuDevice("sensor", options =>
        {
            options.DefaultUnitId = 20;
            options.Timeout = TimeSpan.FromSeconds(2);
        });
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<ModbusDeviceRegistry>();
        registry.Get("plc").DefaultUnitId.ShouldBe((byte)10);
        registry.Get("sensor").DefaultUnitId.ShouldBe((byte)20);
        registry.Get("plc").DefaultTimeout.ShouldBe(TimeSpan.FromSeconds(1));
        registry.Get("sensor").DefaultTimeout.ShouldBe(TimeSpan.FromSeconds(2));
        registry.Get("plc").DefaultUnitId = 30;
        registry.Get("sensor").DefaultUnitId.ShouldBe((byte)20);
    }

    [Fact]
    public async Task GetRequiredService_DuplicateNames_ThrowsArgumentException()
    {
        var services = new ServiceCollection();
        services.AddKableModbusTcpDevice("duplicate", _ => { });
        services.AddKableModbusRtuDevice("duplicate", _ => { });
        await using var provider = services.BuildServiceProvider();
        Should.Throw<ArgumentException>(() => provider.GetRequiredService<ModbusDeviceRegistry>());
    }
}
