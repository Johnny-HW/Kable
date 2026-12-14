namespace Kable.OpcUa.Tests;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class OpcUaHardeningTests
{
    [Fact]
    public void LegacyStringConstructor_WhenInspected_IsMarkedObsolete()
    {
        var ctor = typeof(OpcUaClientBridge).GetConstructor(
            new[] { typeof(string), typeof(bool), typeof(uint), typeof(Microsoft.Extensions.Logging.ILogger<OpcUaClientBridge>) });
        ctor.ShouldNotBeNull();
        ctor.GetCustomAttribute<ObsoleteAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public async Task DisposedBridge_AllOperations_ThrowObjectDisposedCleanly()
    {
        var bridge = new OpcUaClientBridge(new OpcUaOptions { EndpointUrl = "opc.tcp://127.0.0.1:4840" });
        var first = bridge.DisposeAsync().AsTask();
        var second = bridge.DisposeAsync().AsTask();
        second.ShouldBeSameAs(first);
        await first;

        await Should.ThrowAsync<ObjectDisposedException>(() => bridge.ConnectAsync());
        await Should.ThrowAsync<ObjectDisposedException>(() => bridge.SubscribeAsync(new[] { "ns=2;s=v" }));
        await Should.ThrowAsync<ObjectDisposedException>(() => bridge.ReadNodesAsync(new[] { "ns=2;s=v" }));
        await Should.ThrowAsync<ObjectDisposedException>(() =>
            bridge.WriteNodesAsync(new[] { new KeyValuePair<string, object>("ns=2;s=v", 1) }));
    }
}
