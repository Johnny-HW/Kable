namespace Kable.Gem.Tests.Acceptance;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem;
using Kable.Gem.Host;
using Kable.Gem.States;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Testing.Faults;

internal sealed class GemAcceptancePair : IAsyncDisposable
{
    public GemAcceptancePair(HsmsServerGemTransport transport, GemEngine engine, GemHostSimulator host)
    {
        Transport = transport;
        Engine = engine;
        Host = host;
    }

    public HsmsServerGemTransport Transport { get; }
    public GemEngine Engine { get; }
    public GemHostSimulator Host { get; }

    public static async Task<GemAcceptancePair> CreateAsync(
        GemOptions? gemOptions = null,
        ushort sessionId = 1,
        bool connectHost = true,
        bool waitCommunicating = true)
    {
        gemOptions ??= new GemOptions { DeviceId = sessionId, ModelName = "KABLE-EQ", SoftwareRevision = "3.0.2" };
        var serverOptions = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = sessionId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        };

        var transport = new HsmsServerGemTransport(serverOptions);
        var engine = new GemEngine(transport, gemOptions, ownsTransport: false);
        await engine.StartAsync();

        var host = new GemHostSimulator(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = transport.Server.Port,
            SessionId = sessionId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T5ConnectSeparation = TimeSpan.Zero
        });

        if (connectHost)
        {
            await ConnectAndWaitAsync(engine, host, waitCommunicating);
        }

        return new GemAcceptancePair(transport, engine, host);
    }

    public static async Task ConnectAndWaitAsync(
        GemEngine engine,
        GemHostSimulator host,
        bool waitCommunicating = true,
        TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(5);
        var commTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCommChanged(object? _, GemStateChangedEventArgs<GemCommState> e)
        {
            if (e.CurrentState == GemCommState.Communicating)
            {
                commTcs.TrySetResult();
            }
        }

        if (waitCommunicating)
        {
            engine.State.CommStateChanged += OnCommChanged;
            if (engine.State.IsCommunicating)
            {
                commTcs.TrySetResult();
            }
        }

        try
        {
            await host.ConnectAsync();
            if (waitCommunicating)
            {
                await commTcs.Task.WaitAsync(limit);
            }
        }
        finally
        {
            if (waitCommunicating)
            {
                engine.State.CommStateChanged -= OnCommChanged;
            }
        }
    }

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not satisfied before timeout.");
            }

            await Task.Delay(15);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await Engine.DisposeAsync();
        await Transport.DisposeAsync();
    }
}

internal sealed class FaultServerListener : IConnectionListener
{
    private readonly Channel<IConnectionContext> _pending = Channel.CreateUnbounded<IConnectionContext>();
    private readonly CancellationTokenSource _stopped = new();
    private int _disposed;

    public void EnqueuePeer(FaultInjectionConnectionContext faultContext)
    {
        _pending.Writer.TryWrite(new PeerFaultConnectionContext(faultContext));
    }

    public async ValueTask<IConnectionContext> AcceptAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopped.Token);
        return await _pending.Reader.ReadAsync(linked.Token);
    }

    public void Stop()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _stopped.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _pending.Writer.TryComplete();
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                _stopped.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _pending.Writer.TryComplete();
            _stopped.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private sealed class PeerFaultConnectionContext(FaultInjectionConnectionContext inner) : IConnectionContext
    {
        public string ConnectionId { get; } = $"{inner.ConnectionId}-peer";
        public string EndpointDescription => inner.EndpointDescription;
        public PipeReader Input => inner.PeerInput;
        public PipeWriter Output => inner.PeerOutput;
        public CancellationToken ConnectionClosed => inner.ConnectionClosed;
        public void Abort(string reason) => inner.Abort(reason);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
