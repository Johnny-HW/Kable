namespace Kable.Tests.Cases.Simple;

using System;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Simple;
using Kable.Transports;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class KableSimpleTests
{
    [Fact]
    public async Task KableSimple_OpenTcpAndQuery_ReceivesResponse()
    {
        await using var listener = new TcpConnectionListener(IPAddress.Loopback, 0);
        int port = ((IPEndPoint)listener.LocalEndPoint).Port;

        var serverTask = Task.Run(async () =>
        {
            await using var serverCtx = await listener.AcceptAsync();
            var readResult = await serverCtx.Input.ReadAsync();
            serverCtx.Input.AdvanceTo(readResult.Buffer.End);

            byte[] resp = Encoding.ASCII.GetBytes("24.5\n");
            await serverCtx.Output.WriteAsync(resp);
            await serverCtx.Output.FlushAsync();
            await Task.Delay(200);
        });

        await using var client = await KableSimple.OpenTcpAsync("127.0.0.1", port);
        client.IsConnected.ShouldBeTrue();

        string answer = await client.QueryAsync("READ_TEMP", TimeSpan.FromSeconds(3));
        answer.ShouldBe("24.5");

        await serverTask;
    }

    [Fact]
    public async Task KableSimple_LineReceivedEvent_FiresOnIncomingData()
    {
        await using var listener = new TcpConnectionListener(IPAddress.Loopback, 0);
        int port = ((IPEndPoint)listener.LocalEndPoint).Port;

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientConnectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            await using var serverCtx = await listener.AcceptAsync();
            await clientConnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            byte[] msg = Encoding.ASCII.GetBytes("$EVENT_READY\n");
            await serverCtx.Output.WriteAsync(msg);
            await serverCtx.Output.FlushAsync();
            await Task.Delay(200);
        });

        await using var client = await KableSimple.OpenTcpAsync("127.0.0.1", port);
        client.LineReceived += line => tcs.TrySetResult(line);

        // Signal server that client listener is ready
        clientConnectedTcs.TrySetResult();

        var received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        received.ShouldBe("$EVENT_READY");

        await serverTask;
    }

    [Fact]
    public async Task KableSimple_DisconnectedEvent_SurfacesExceptionOnRemoteAbort()
    {
        await using var listener = new TcpConnectionListener(IPAddress.Loopback, 0);
        int port = ((IPEndPoint)listener.LocalEndPoint).Port;

        var disconnectedTcs = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientConnectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var serverTask = Task.Run(async () =>
        {
            await using var serverCtx = await listener.AcceptAsync();
            await clientConnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Abruptly abort connection
            serverCtx.Abort("Server forced reset");
        });

        await using var client = await KableSimple.OpenTcpAsync("127.0.0.1", port);
        client.Disconnected += ex => disconnectedTcs.TrySetResult(ex);

        clientConnectedTcs.TrySetResult();

        var ex = await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ex.ShouldNotBeNull();
        ex.ShouldBeAssignableTo<Exception>();

        await serverTask;
    }

    [Fact]
    public async Task KableSimple_OpenNamedPipeAndQuery_ReceivesResponse()
    {
        string pipeName = "kable_simple_test_pipe_" + Guid.NewGuid().ToString("N")[..8];
        var serverPipe = new System.IO.Pipes.NamedPipeServerStream(
            pipeName,
            System.IO.Pipes.PipeDirection.InOut,
            1,
            System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous);

        var serverWait = serverPipe.WaitForConnectionAsync();

        var serverTask = Task.Run(async () =>
        {
            await serverWait;
            byte[] buf = new byte[256];
            int read = await serverPipe.ReadAsync(buf, 0, buf.Length);
            string req = Encoding.ASCII.GetString(buf, 0, read).Trim();
            req.ShouldBe("IDENT?");

            byte[] resp = Encoding.ASCII.GetBytes("KABLE_DEVICE_V1\n");
            await serverPipe.WriteAsync(resp, 0, resp.Length);
            await serverPipe.FlushAsync();
        });

        await using var client = await KableSimple.OpenNamedPipeAsync(pipeName);
        client.IsConnected.ShouldBeTrue();

        string answer = await client.QueryAsync("IDENT?", TimeSpan.FromSeconds(3));
        answer.ShouldBe("KABLE_DEVICE_V1");

        await serverTask;
        serverPipe.Dispose();
    }
}
