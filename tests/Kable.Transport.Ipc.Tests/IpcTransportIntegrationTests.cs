namespace Kable.Tests.Cases.Transports;

using System;
using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Engine;
using Kable.Transport.Ipc;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class IpcTransportIntegrationTests
{
    [Fact]
    public async Task IpcNamedPipe_ClientServerRoundTrip_TransfersDataSeamlessly()
    {
        string pipeName = "Kable_Test_Pipe_" + Guid.NewGuid().ToString("N");
        await using var server = new IpcNamedPipeServerListener(pipeName);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            await using var serverCtx = await server.AcceptAsync(cts.Token);
            var readResult = await serverCtx.Input.ReadAsync(cts.Token);
            var received = Encoding.ASCII.GetString(System.Buffers.BuffersExtensions.ToArray(readResult.Buffer));
            serverCtx.Input.AdvanceTo(readResult.Buffer.End);
            return received;
        });

        var clientFactory = new IpcNamedPipeClientFactory(pipeName);
        await using var clientCtx = await clientFactory.ConnectAsync(cts.Token);

        var message = "PING_IPC_MSG\n";
        var bytes = Encoding.ASCII.GetBytes(message);
        await clientCtx.Output.WriteAsync(bytes, cts.Token);
        await clientCtx.Output.FlushAsync(cts.Token);

        var receivedText = await serverTask;

        receivedText.ShouldBe("PING_IPC_MSG\n");
    }

    [Fact]
    public async Task KableSession_OverIpcNamedPipe_CompletesRequestAsyncSuccessfully()
    {
        string pipeName = "Kable_Session_Pipe_" + Guid.NewGuid().ToString("N");
        await using var server = new IpcNamedPipeServerListener(pipeName);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var requestCompleted = new AsyncTestSignal();

        var serverTask = Task.Run(async () =>
        {
            await using var ctx = await server.AcceptAsync(cts.Token);
            while (!cts.IsCancellationRequested)
            {
                var res = await ctx.Input.ReadAsync(cts.Token);
                var buf = res.Buffer;
                if (buf.Length > 0)
                {
                    var responseBytes = Encoding.ASCII.GetBytes("STATUS_OK\n");
                    await ctx.Output.WriteAsync(responseBytes, cts.Token);
                    await ctx.Output.FlushAsync(cts.Token);
                    ctx.Input.AdvanceTo(buf.End);
                    break;
                }
                ctx.Input.AdvanceTo(buf.Start, buf.End);
                if (res.IsCompleted) break;
            }

            await Task.WhenAny(requestCompleted.WaitAsync(cts.Token), Task.Delay(2000, cts.Token));
        });

        var clientFactory = new IpcNamedPipeClientFactory(pipeName);
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        await using var session = new KableSession<string>(clientFactory, codec);
        await session.StartAsync(cts.Token);

        var response = await session.RequestAsync<string>("GET_STATUS", TimeSpan.FromSeconds(3), cts.Token);
        response.ShouldBe("STATUS_OK");

        requestCompleted.Set();
        await session.StopAsync();
        await serverTask;
    }

    [Fact]
    public async Task TC_TRN_202_IpcDaemon_ClientProcessCrash_HostContinuesWithoutCrashing()
    {
        string pipeName = "Kable_Daemon_Test_" + Guid.NewGuid().ToString("N");
        await using var server = new IpcNamedPipeServerListener(pipeName);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var client1Factory = new IpcNamedPipeClientFactory(pipeName);
        var accept1Task = server.AcceptAsync(cts.Token);
        var client1Ctx = await client1Factory.ConnectAsync(cts.Token);
        var serverCtx1 = await accept1Task;

        await client1Ctx.DisposeAsync();

        var client2Factory = new IpcNamedPipeClientFactory(pipeName);
        var accept2Task = server.AcceptAsync(cts.Token);
        var client2Ctx = await client2Factory.ConnectAsync(cts.Token);
        var serverCtx2 = await accept2Task;

        var serverReadTask = Task.Run(async () =>
        {
            var res = await serverCtx2.Input.ReadAsync(cts.Token);
            var text = Encoding.ASCII.GetString(System.Buffers.BuffersExtensions.ToArray(res.Buffer));
            serverCtx2.Input.AdvanceTo(res.Buffer.End);
            return text;
        });

        var testMsg = Encoding.ASCII.GetBytes("HELLO_CLIENT_2\n");
        await client2Ctx.Output.WriteAsync(testMsg, cts.Token);
        await client2Ctx.Output.FlushAsync(cts.Token);

        var received = await serverReadTask;
        received.ShouldBe("HELLO_CLIENT_2\n");

        await client2Ctx.DisposeAsync();
        await serverCtx1.DisposeAsync();
        await serverCtx2.DisposeAsync();
    }
}
