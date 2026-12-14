namespace Kable.EtherNetIp.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class EtherNetIpClientTests
{
    [Fact]
    public async Task ConnectAndDisconnect_Session_RegistersAndUnregisters()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });

        await client.ConnectAsync();
        client.IsConnected.ShouldBeTrue();
        client.SessionHandle.ShouldNotBe(0u);

        await client.DisconnectAsync();
        client.IsConnected.ShouldBeFalse();
        client.SessionHandle.ShouldBe(0u);

        await WaitUntilAsync(() => server.UnregisterCount >= 1);
        server.UnregisterCount.ShouldBe(1);
    }

    [Fact]
    public async Task ListIdentityAndReadIdentity_ConnectedClient_ReturnDeviceMetadata()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();

        var listed = await client.ListIdentityAsync();
        listed.VendorId.ShouldBe((ushort)0x1234);
        listed.ProductCode.ShouldBe((ushort)0x0056);
        listed.ProductName.ShouldBe("Generic-EIP-Adapter");

        var read = await client.ReadIdentityAsync();
        read.VendorId.ShouldBe(listed.VendorId);
        read.SerialNumber.ShouldBe(listed.SerialNumber);
        read.ProductName.ShouldBe(listed.ProductName);
    }

    [Fact]
    public async Task WriteAndReadAssembly150_ViaDi_RoundTripsPayload()
    {
        await using var server = new MockEtherNetIpServer();
        var services = new ServiceCollection();
        services.AddKableEtherNetIp(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = server.Port;
            o.Timeout = TimeSpan.FromSeconds(3);
        });

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IEtherNetIpClient>();

        await client.ConnectAsync();
        byte[] expected = [0xAA, 0x55, 0x01, 0xFF];
        await client.WriteAssemblyAsync(150, expected);

        byte[] actual = await client.ReadAssemblyAsync(150);
        actual.ShouldBe(expected);

        // Also verify 16-bit EPATH instance via generic Get/SetAttributeSingleAsync
        byte[] extPayload = [0x11, 0x22, 0x33];
        await client.SetAttributeSingleAsync(0x04, 300, 0x03, extPayload);
        (await client.GetAttributeSingleAsync(0x04, 300, 0x03)).ShouldBe(extPayload);
    }

    [Fact]
    public async Task ReadAssembly_CipErrorStatus_ThrowsEtherNetIpExceptionWithStatusCodes()
    {
        await using var server = new MockEtherNetIpServer();
        server.InjectCipError(0x04, 150, generalStatus: 0x0C, 0x0102);

        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();
        var ex = await Should.ThrowAsync<EtherNetIpException>(() => client.ReadAssemblyAsync(150));

        ex.CipGeneralStatus.ShouldBe((byte)0x0C);
        ex.CipAdditionalStatus.ShouldBe(new ushort[] { 0x0102 });
    }

    [Fact]
    public async Task ReadAssembly_TimeoutAndCancellation_ThrowExpectedExceptions()
    {
        await using var server = new MockEtherNetIpServer();
        server.SetAssembly(150, [0x01, 0x02]);
        server.ResponseDelay = TimeSpan.FromSeconds(2);

        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Timeout = TimeSpan.FromSeconds(5)
        });

        // Connect before enabling delay for deterministic request timeout test
        server.ResponseDelay = TimeSpan.Zero;
        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(2);
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            await Should.ThrowAsync<OperationCanceledException>(() => client.ReadAssemblyAsync(150, cts.Token));
        }

        // Reconnect after cancellation closed the session, then test DeviceTimeoutException
        await client.DisconnectAsync();
        server.ResponseDelay = TimeSpan.Zero;
        client.DefaultTimeout = TimeSpan.FromSeconds(3);
        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(2);
        client.DefaultTimeout = TimeSpan.FromMilliseconds(100);
        await Should.ThrowAsync<DeviceTimeoutException>(() => client.ReadAssemblyAsync(150));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 40 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
