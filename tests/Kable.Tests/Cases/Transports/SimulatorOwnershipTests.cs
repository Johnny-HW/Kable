namespace Kable.Tests.Cases.Transports;

using System.Reflection;
using Kable.Codecs;
using Kable.Extensions;
using Kable.Transports.Simulators;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SimulatorOwnershipTests
{
    [Fact]
    public async Task SimulatorIsCreatedOnStartAndDisposedWithSession()
    {
        MockHardwareSimulator? simulator = null;
        var builder = new KableClientBuilder<string>().UseCodec(new AsciiLineCodec())
            .UseSimulator(sim => simulator = sim.OnCommand("PING", "PONG"));
        simulator.ShouldBeNull();
        await using var session = builder.Build();
        simulator.ShouldBeNull();
        await session.StartAsync();
        simulator.ShouldNotBeNull();
        (await session.RequestAsync<string>("PING", TimeSpan.FromSeconds(3))).ShouldBe("PONG");
        var loop = (Task)typeof(MockHardwareSimulator).GetField("_processingLoopTask", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(simulator)!;
        await session.DisposeAsync();
        loop.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public async Task BuilderCreatesIndependentSimulatorForEachSession()
    {
        var builder = new KableClientBuilder<string>().UseCodec(new AsciiLineCodec())
            .UseSimulator(sim => sim.OnCommand("PING", "PONG"));
        await using var first = builder.Build();
        await using var second = builder.Build();
        await first.StartAsync();
        await second.StartAsync();
        await first.DisposeAsync();
        (await second.RequestAsync<string>("PING", TimeSpan.FromSeconds(3))).ShouldBe("PONG");
    }
}
