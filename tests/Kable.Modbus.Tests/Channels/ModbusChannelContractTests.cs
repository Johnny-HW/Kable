namespace Kable.Modbus.Tests.Channels;

using System;
using System.Reflection;
using FluentAssertions;
using Kable.Channels;
using Xunit;

public sealed class ModbusChannelContractTests
{
    [Theory]
    [InlineData(typeof(IKableModbusChannel))]
    [InlineData(typeof(KableModbusDeviceChannel))]
    public void ModbusChannelContracts_ImplementAsyncDisposableOnly_WithoutSyncDispose(Type contractType)
    {
        typeof(IAsyncDisposable).IsAssignableFrom(contractType).Should().BeTrue();
        typeof(IDisposable).IsAssignableFrom(contractType).Should().BeFalse();
        contractType.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance).Should().BeNull();
    }

    [Theory]
    [InlineData(typeof(IKableModbusChannel))]
    [InlineData(typeof(KableModbusDeviceChannel))]
    public void ModbusChannelContracts_DoNotExposeSyncOpenOrClose(Type channelType)
    {
        channelType.GetMethod("Open", BindingFlags.Public | BindingFlags.Instance).Should().BeNull();
        channelType.GetMethod("Close", BindingFlags.Public | BindingFlags.Instance).Should().BeNull();
    }
}
