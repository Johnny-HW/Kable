namespace Kable.Xgt.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class XgtClientTests
{
    [Fact]
    public async Task ConnectAndDisconnect_ViaDi_RoundTripsContinuousBytesAndWords()
    {
        await using var server = new MockXgtServer();
        var services = new ServiceCollection();
        services.AddKableXgt(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = server.Port;
            o.Timeout = TimeSpan.FromSeconds(3);
        });

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IXgtClient>();

        await client.ConnectAsync();
        Assert.True(client.IsConnected);

        byte[] expectedBytes = [0x11, 0x22, 0x33, 0x44, 0x55];
        await client.WriteBytesAsync("%DB200", expectedBytes);
        byte[] actualBytes = await client.ReadBytesAsync("%DB200", expectedBytes.Length);
        Assert.Equal(expectedBytes, actualBytes);

        ushort[] expectedWords = [0x1234, 0xABCD, 0x00FF];
        await client.WriteWordsAsync("%MW100", expectedWords);
        ushort[] actualWords = await client.ReadWordsAsync("%MW100", expectedWords.Length);
        Assert.Equal(expectedWords, actualWords);

        // Verify %MW100 maps to %MB200 byte space
        byte[] rawFromWordAddr = await client.ReadBytesAsync("%MB200", 6);
        Assert.Equal([0x34, 0x12, 0xCD, 0xAB, 0xFF, 0x00], rawFromWordAddr);

        await client.DisconnectAsync();
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task BitAndIndividualVariableReadWrite_RoundTripsAccurately()
    {
        await using var server = new MockXgtServer();
        await using var client = new XgtClient(new XgtOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();

        await client.WriteBitAsync("%MX0", true);
        await client.WriteBitAsync("%MX17", true);
        await client.WriteBitAsync("%MW2.5", true);

        Assert.True(await client.ReadBitAsync("%MX0"));
        Assert.False(await client.ReadBitAsync("%MX1"));
        Assert.True(await client.ReadBitAsync("%MX17"));
        Assert.True(await client.ReadBitAsync("%MX37"));

        await client.WriteBitAsync("%MX0", false);
        Assert.False(await client.ReadBitAsync("%MX0"));

        byte[] dwordBytes = [0x78, 0x56, 0x34, 0x12];
        await client.WriteVariableAsync("%DD10", dwordBytes);
        Assert.Equal(dwordBytes, await client.ReadVariableAsync("%DD10"));

        byte[] wordBytes = [0xEF, 0xBE];
        await client.WriteVariableAsync("%DW20", wordBytes);
        Assert.Equal(wordBytes, await client.ReadVariableAsync("%DW20"));
    }

    [Fact]
    public async Task PlcErrorStatus_ThrowsXgtExceptionWithStatusAndCode()
    {
        await using var server = new MockXgtServer();
        server.InjectError("%MB50", errorStatus: 0xFFFF, errorCode: 0x0011);

        await using var client = new XgtClient(new XgtOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();

        var ex = await Assert.ThrowsAsync<XgtException>(() => client.ReadBytesAsync("%MB50", 4));
        Assert.Equal((ushort)0xFFFF, ex.ErrorStatus);
        Assert.Equal((ushort)0x0011, ex.ErrorCode);
    }

    [Fact]
    public async Task ConcurrentRequests_OutOfOrderResponses_MultiplexByInvokeId()
    {
        await using var server = new MockXgtServer();
        await using var client = new XgtClient(new XgtOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });

        await client.ConnectAsync();

        ushort[] slowExpected = [0x1111, 0x2222];
        ushort[] fastExpected = [0xAAAA, 0xBBBB];
        await client.WriteWordsAsync("%MW10", slowExpected);
        await client.WriteWordsAsync("%MW20", fastExpected);

        server.SetVariableDelay("%MW10", TimeSpan.FromMilliseconds(220));
        server.SetVariableDelay("%MW20", TimeSpan.Zero);

        var firstCompleted = string.Empty;
        Task<ushort[]> slowTask = TrackCompletionAsync(client.ReadWordsAsync("%MW10", 2), "slow");

        // Yield briefly so slowTask transmits its InvokeId first, then fastTask overtakes on the wire
        await Task.Delay(25);
        Task<ushort[]> fastTask = TrackCompletionAsync(client.ReadWordsAsync("%MW20", 2), "fast");

        ushort[][] results = await Task.WhenAll(slowTask, fastTask);
        Assert.Equal("fast", firstCompleted);
        Assert.Equal(slowExpected, results[0]);
        Assert.Equal(fastExpected, results[1]);

        async Task<ushort[]> TrackCompletionAsync(Task<ushort[]> task, string tag)
        {
            ushort[] value = await task;
            Interlocked.CompareExchange(ref firstCompleted, tag, string.Empty);
            return value;
        }
    }

    [Fact]
    public async Task TimeoutAndFailFastDisconnect_ThrowExpectedExceptions()
    {
        await using var server = new MockXgtServer();
        await using var client = new XgtClient(new XgtOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });

        await client.ConnectAsync();
        await client.WriteWordsAsync("%MW10", new ushort[] { 0x0001 });

        server.ResponseDelay = TimeSpan.FromSeconds(2);
        client.DefaultTimeout = TimeSpan.FromMilliseconds(100);
        await Assert.ThrowsAsync<DeviceTimeoutException>(() => client.ReadWordsAsync("%MW10", 1));

        client.DefaultTimeout = TimeSpan.FromSeconds(3);
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadWordsAsync("%MW10", 1, cts.Token));
        }

        // Reconnect, start an in-flight delayed read, and drop the TCP connection mid-flight for Fail-Fast
        await client.DisconnectAsync();
        server.ResponseDelay = TimeSpan.Zero;
        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(5);
        Task<ushort[]> inFlight = client.ReadWordsAsync("%MW10", 1);
        await Task.Delay(40);
        server.CloseAllClients();

        await Assert.ThrowsAsync<DeviceDisconnectedException>(() => inFlight);
    }
}
