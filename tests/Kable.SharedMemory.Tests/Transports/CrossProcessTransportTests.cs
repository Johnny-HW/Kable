namespace Kable.SharedMemory.Tests.Transports;

using System.Diagnostics;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class CrossProcessTransportTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1048576)]
    public async Task IndependentProcess_EchoesAllBytes_ThroughNamedMappingAndEvents(int length)
    {
        string name = "process_echo_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 1024);
        using var peer = StartPeer("echo", name, length);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            (await peer.StandardOutput.ReadLineAsync(timeout.Token)).ShouldBe("READY");
            byte[] payload = TransportTestSupport.Pattern(length);
            Task<byte[]> receive = TransportTestSupport.ReceiveAsync(server.Input, length, timeout.Token);
            await TransportTestSupport.SendAsync(server.Output, payload, 4097, timeout.Token);
            (await receive).ShouldBe(payload);
            await peer.StandardInput.WriteLineAsync("STOP");
            await peer.WaitForExitAsync(timeout.Token);
            peer.ExitCode.ShouldBe(0);
            (await peer.StandardOutput.ReadToEndAsync(timeout.Token)).ShouldContain("DONE");
            (await peer.StandardError.ReadToEndAsync(timeout.Token)).ShouldBe(string.Empty);
        }
        finally { if (!peer.HasExited) peer.Kill(entireProcessTree: true); }
    }

    [Fact]
    public async Task IndependentProcess_PeerClosure_IsObservedWithoutPolling()
    {
        string name = "process_close_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        using var peer = StartPeer("close", name, 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            (await peer.StandardOutput.ReadLineAsync(timeout.Token)).ShouldBe("READY");
            await server.DisposeAsync();
            await peer.WaitForExitAsync(timeout.Token);
            peer.ExitCode.ShouldBe(0);
            (await peer.StandardOutput.ReadToEndAsync(timeout.Token)).ShouldContain("CLOSED");
            (await peer.StandardError.ReadToEndAsync(timeout.Token)).ShouldBe(string.Empty);
        }
        finally { if (!peer.HasExited) peer.Kill(entireProcessTree: true); }
    }

    private static Process StartPeer(string mode, string name, int bytes)
    {
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string dll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../Kable.SharedMemory.TestPeer/bin", configuration,
            "net10.0-windows/Kable.SharedMemory.TestPeer.dll"));
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { dll, mode, name, bytes.ToString() }) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start the IPC test peer.");
    }
}
