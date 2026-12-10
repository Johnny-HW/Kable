namespace Kable.Gem300.Tests.Acceptance;

using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Host;
using Kable.Gem.Modeling;
using Kable.Gem.States;
using Kable.Gem.Transports;
using Kable.Gem300.Host;
using Kable.Hsms;
using Kable.Testing.Faults;
using Microsoft.Extensions.DependencyInjection;

internal sealed class Gem300AcceptancePair : IAsyncDisposable
{
    private readonly ServiceProvider? _provider;

    private Gem300AcceptancePair(
        ServiceProvider? provider,
        IGem300Engine equipment,
        Gem300HostSimulator host,
        HsmsServerGemTransport transport,
        GemModelDocument model)
    {
        _provider = provider;
        Equipment = equipment;
        Host = host;
        Transport = transport;
        Model = model;
    }

    public IGem300Engine Equipment { get; }
    public Gem300HostSimulator Host { get; }
    public HsmsServerGemTransport Transport { get; }
    public GemModelDocument Model { get; }

    public static string GetModelYamlPath([CallerFilePath] string callerPath = "")
        => Path.Combine(Path.GetDirectoryName(callerPath)!, "gem-model.yaml");

    public static Task<GemModelDocument> LoadFabModelAsync()
        => GemModelYamlLoader.LoadFromFileAsync(GetModelYamlPath());

    public static async Task<Gem300AcceptancePair> CreateAsync(
        Action<Gem300Options>? configureGem300 = null,
        Action<GemOptions>? configureGem = null,
        bool connectHost = true,
        bool waitCommunicating = true)
    {
        GemModelDocument doc = await LoadFabModelAsync();
        ushort deviceId = doc.DeviceId ?? 10;

        var services = new ServiceCollection();
        services.AddKableGem(
            gem =>
            {
                _ = doc.ToGemOptions(gem);
                configureGem?.Invoke(gem);
            },
            hsms =>
            {
                hsms.Host = "127.0.0.1";
                hsms.Port = 0;
                hsms.SessionId = deviceId;
                hsms.T3ReplyTimeout = TimeSpan.FromSeconds(5);
                hsms.T7NotSelectedTimeout = TimeSpan.FromSeconds(10);
            });
        services.AddKableGem300(configureGem300);

        ServiceProvider provider = services.BuildServiceProvider();
        IGem300Engine equipment = provider.GetRequiredService<IGem300Engine>();
        var transport = (HsmsServerGemTransport)provider.GetRequiredService<IGemTransport>();
        _ = equipment.ApplyModel(doc);
        await equipment.StartAsync();

        var host = new Gem300HostSimulator(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = transport.Server.Port,
            SessionId = deviceId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T5ConnectSeparation = TimeSpan.Zero
        });

        if (connectHost)
        {
            await ConnectAndWaitAsync(equipment.Gem, host.Gem, waitCommunicating);
        }

        return new Gem300AcceptancePair(provider, equipment, host, transport, doc);
    }

    public static async Task ConnectAndWaitAsync(
        IGemEngine engine,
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
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
        else
        {
            await Equipment.DisposeAsync();
            await Transport.DisposeAsync();
        }
    }
}

internal sealed class FaultServerListener : IConnectionListener
{
    private readonly Channel<IConnectionContext> _pending = Channel.CreateUnbounded<IConnectionContext>();
    private readonly CancellationTokenSource _stopped = new();
    private int _disposed;

    public void EnqueuePeer(FaultInjectionConnectionContext faultContext)
        => _pending.Writer.TryWrite(new PeerFaultConnectionContext(faultContext));

    public async ValueTask<IConnectionContext> AcceptAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopped.Token);
        return await _pending.Reader.ReadAsync(linked.Token);
    }

    public void Stop()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _stopped.Cancel();
            _pending.Writer.TryComplete();
        }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _stopped.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class PeerFaultConnectionContext : IConnectionContext
    {
        private readonly FaultInjectionConnectionContext _inner;

        public PeerFaultConnectionContext(FaultInjectionConnectionContext inner)
        {
            _inner = inner;
        }

        public string ConnectionId => _inner.ConnectionId + "-peer";
        public string EndpointDescription => _inner.EndpointDescription;
        public PipeReader Input => _inner.PeerInput;
        public PipeWriter Output => _inner.PeerOutput;
        public CancellationToken ConnectionClosed => _inner.ConnectionClosed;

        public void Abort(string reason) => _inner.Abort(reason);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
