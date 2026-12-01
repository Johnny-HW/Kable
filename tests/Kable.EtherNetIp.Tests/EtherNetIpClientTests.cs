namespace Kable.EtherNetIp.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class EtherNetIpClientTests
{
    [Fact]
    public async Task ConnectAndDisconnect_RegistersAndUnregistersSession()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });

        await client.ConnectAsync();
        Assert.True(client.IsConnected);
        Assert.NotEqual(0u, client.SessionHandle);

        await client.DisconnectAsync();
        Assert.False(client.IsConnected);
        Assert.Equal(0u, client.SessionHandle);

        await WaitUntilAsync(() => server.UnregisterCount >= 1);
        Assert.Equal(1, server.UnregisterCount);
    }

    [Fact]
    public async Task ListIdentityAndReadIdentity_ReturnDeviceMetadata()
    {
        await using var server = new MockEtherNetIpServer();
        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();

        var listed = await client.ListIdentityAsync();
        Assert.Equal((ushort)0x1234, listed.VendorId);
        Assert.Equal((ushort)0x0056, listed.ProductCode);
        Assert.Equal("Generic-EIP-Adapter", listed.ProductName);

        var read = await client.ReadIdentityAsync();
        Assert.Equal(listed.VendorId, read.VendorId);
        Assert.Equal(listed.SerialNumber, read.SerialNumber);
        Assert.Equal(listed.ProductName, read.ProductName);
    }

    [Fact]
    public async Task WriteAndReadAssembly150_RoundTripsPayloadViaDi()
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
        Assert.Equal(expected, actual);

        // Also verify 16-bit EPATH instance via generic Get/SetAttributeSingleAsync
        byte[] extPayload = [0x11, 0x22, 0x33];
        await client.SetAttributeSingleAsync(0x04, 300, 0x03, extPayload);
        Assert.Equal(extPayload, await client.GetAttributeSingleAsync(0x04, 300, 0x03));
    }

    [Fact]
    public async Task CipErrorStatus_ThrowsEtherNetIpExceptionWithStatusCodes()
    {
        await using var server = new MockEtherNetIpServer();
        server.InjectCipError(0x04, 150, generalStatus: 0x0C, 0x0102);

        await using var client = new EtherNetIpClient(new EtherNetIpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();
        var ex = await Assert.ThrowsAsync<EtherNetIpException>(() => client.ReadAssemblyAsync(150));

        Assert.Equal((byte)0x0C, ex.CipGeneralStatus);
        Assert.Equal(new ushort[] { 0x0102 }, ex.CipAdditionalStatus);
    }

    [Fact]
    public async Task TimeoutAndCancellation_ThrowExpectedExceptions()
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
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadAssemblyAsync(150, cts.Token));
        }

        // Reconnect after cancellation closed the session, then test DeviceTimeoutException
        await client.DisconnectAsync();
        server.ResponseDelay = TimeSpan.Zero;
        client.DefaultTimeout = TimeSpan.FromSeconds(3);
        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(2);
        client.DefaultTimeout = TimeSpan.FromMilliseconds(100);
        await Assert.ThrowsAsync<DeviceTimeoutException>(() => client.ReadAssemblyAsync(150));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 40 && !predicate(); i++)
        {
            await Task.Delay(25).ConfigureAwait(false);
        }
    }
}
