namespace Kable.Modbus.Tests.Channels;

using System;
using System.Reflection;
using Common.Testing.Traits;
using Kable.Channels;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusChannelContractTests
{
    [Theory]
    [InlineData(typeof(IKableModbusChannel))]
    [InlineData(typeof(KableModbusDeviceChannel))]
    public void ModbusChannelContracts_ImplementAsyncDisposableOnly_WithoutSyncDispose(Type contractType)
    {
        typeof(IAsyncDisposable).IsAssignableFrom(contractType).ShouldBeTrue();
        typeof(IDisposable).IsAssignableFrom(contractType).ShouldBeFalse();
        contractType.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance).ShouldBeNull();
    }

    [Theory]
    [InlineData(typeof(IKableModbusChannel))]
    [InlineData(typeof(KableModbusDeviceChannel))]
    public void ModbusChannelContracts_PublicApi_DoNotExposeSyncOpenOrClose(Type channelType)
    {
        channelType.GetMethod("Open", BindingFlags.Public | BindingFlags.Instance).ShouldBeNull();
        channelType.GetMethod("Close", BindingFlags.Public | BindingFlags.Instance).ShouldBeNull();
    }
}
