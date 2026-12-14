namespace Kable.Xgt.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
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
        client.IsConnected.ShouldBeTrue();

        byte[] expectedBytes = [0x11, 0x22, 0x33, 0x44, 0x55];
        await client.WriteBytesAsync("%DB200", expectedBytes);
        byte[] actualBytes = await client.ReadBytesAsync("%DB200", expectedBytes.Length);
        actualBytes.ShouldBe(expectedBytes);

        ushort[] expectedWords = [0x1234, 0xABCD, 0x00FF];
        await client.WriteWordsAsync("%MW100", expectedWords);
        ushort[] actualWords = await client.ReadWordsAsync("%MW100", expectedWords.Length);
        actualWords.ShouldBe(expectedWords);

        // Verify %MW100 maps to %MB200 byte space
        byte[] rawFromWordAddr = await client.ReadBytesAsync("%MB200", 6);
        rawFromWordAddr.ShouldBe(new byte[] { 0x34, 0x12, 0xCD, 0xAB, 0xFF, 0x00 });

        await client.DisconnectAsync();
        client.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task BitAndIndividualVariableReadWrite_ValidTargets_RoundTripsAccurately()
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

        (await client.ReadBitAsync("%MX0")).ShouldBeTrue();
        (await client.ReadBitAsync("%MX1")).ShouldBeFalse();
        (await client.ReadBitAsync("%MX17")).ShouldBeTrue();
        (await client.ReadBitAsync("%MX37")).ShouldBeTrue();

        await client.WriteBitAsync("%MX0", false);
        (await client.ReadBitAsync("%MX0")).ShouldBeFalse();

        byte[] dwordBytes = [0x78, 0x56, 0x34, 0x12];
        await client.WriteVariableAsync("%DD10", dwordBytes);
        (await client.ReadVariableAsync("%DD10")).ShouldBe(dwordBytes);

        byte[] wordBytes = [0xEF, 0xBE];
        await client.WriteVariableAsync("%DW20", wordBytes);
        (await client.ReadVariableAsync("%DW20")).ShouldBe(wordBytes);
    }

    [Fact]
    public async Task ReadBytes_PlcErrorStatus_ThrowsXgtExceptionWithStatusAndCode()
    {
        await using var server = new MockXgtServer();
        server.InjectError("%MB50", errorStatus: 0xFFFF, errorCode: 0x0011);

        await using var client = new XgtClient(new XgtOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();

        var ex = await Should.ThrowAsync<XgtException>(() => client.ReadBytesAsync("%MB50", 4));
        ex.ErrorStatus.ShouldBe((ushort)0xFFFF);
        ex.ErrorCode.ShouldBe((ushort)0x0011);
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
        firstCompleted.ShouldBe("fast");
        results[0].ShouldBe(slowExpected);
        results[1].ShouldBe(fastExpected);

        async Task<ushort[]> TrackCompletionAsync(Task<ushort[]> task, string tag)
        {
            ushort[] value = await task;
            Interlocked.CompareExchange(ref firstCompleted, tag, string.Empty);
            return value;
        }
    }

    [Fact]
    public async Task ReadWords_TimeoutAndFailFastDisconnect_ThrowExpectedExceptions()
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
        await Should.ThrowAsync<DeviceTimeoutException>(() => client.ReadWordsAsync("%MW10", 1));

        client.DefaultTimeout = TimeSpan.FromSeconds(3);
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80)))
        {
            await Should.ThrowAsync<OperationCanceledException>(() => client.ReadWordsAsync("%MW10", 1, cts.Token));
        }

        // Reconnect, start an in-flight delayed read, and drop the TCP connection mid-flight for Fail-Fast
        await client.DisconnectAsync();
        server.ResponseDelay = TimeSpan.Zero;
        await client.ConnectAsync();

        server.ResponseDelay = TimeSpan.FromSeconds(5);
        Task<ushort[]> inFlight = client.ReadWordsAsync("%MW10", 1);
        await Task.Delay(40);
        server.CloseAllClients();

        await Should.ThrowAsync<DeviceDisconnectedException>(() => inFlight);
    }
}
