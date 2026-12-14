namespace Kable.SharedMemory.Tests.Transports;

using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class TransportFaultTests
{
    [Fact]
    public async Task ConsumerCompletesInput_NextInboundPublication_StopsConnection()
    {
        string name = "reader_fault_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        CancellationToken closed = server.ConnectionClosed;
        server.Input.Complete();
        await client.Output.WriteAsync(new byte[] { 1 });
        await Should.ThrowAsync<OperationCanceledException>(() =>
            Task.Delay(Timeout.Infinite, closed).WaitAsync(TimeSpan.FromSeconds(5)));
        await server.DisposeAsync();
        await client.DisposeAsync();
    }

    [Fact]
    public async Task OutputFails_PumpClosesBothEndpoints_AndDisposalFinishes()
    {
        string name = "writer_fault_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        CancellationToken closed = client.ConnectionClosed;
        client.Output.Complete(new IOException("injected output failure"));
        await Should.ThrowAsync<OperationCanceledException>(() =>
            Task.Delay(Timeout.Infinite, closed).WaitAsync(TimeSpan.FromSeconds(5)));
        var result = await server.Input.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        result.IsCompleted.ShouldBeTrue();
        server.Input.AdvanceTo(result.Buffer.End);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }
}
