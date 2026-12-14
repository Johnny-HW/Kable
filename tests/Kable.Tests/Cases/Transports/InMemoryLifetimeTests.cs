namespace Kable.Tests.Cases.Transports;

using Kable.Transports;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class InMemoryLifetimeTests
{
    [Fact]
    public async Task AbortThenDisposeCompletesPeerInput()
    {
        var (client, server) = InMemoryConnectionContext.CreatePair();
        await using var serverScope = server;
        client.Abort("test");
        await client.DisposeAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var read = await server.Input.ReadAsync(deadline.Token);
        read.IsCompleted.ShouldBeTrue();
        server.Input.AdvanceTo(read.Buffer.End);
        client.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();
        await client.DisposeAsync();
    }
}
