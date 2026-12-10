namespace Kable.Transports.Simulators;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

/// <summary>Creates a fresh simulator per connection and transfers its lifetime to the context.</summary>
internal sealed class SimulatorConnectionFactory(Action<MockHardwareSimulator> configure) : IConnectionFactory
{
    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        OwnedContext? context = new OwnedContext();
        try
        {
            context.Start(configure);
            ct.ThrowIfCancellationRequested();
            var result = context;
            context = null;
            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SimulatorConnectionFactory] ConnectAsync failed: {ex.Message}");
            throw;
        }
        finally
        {
            if (context != null)
            {
                await context.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed class OwnedContext : IConnectionContext
    {
        private readonly InMemoryConnectionContext _client;
        private readonly MockHardwareSimulator _simulator;
        private int _disposed;

        public OwnedContext()
        {
            var (client, server) = InMemoryConnectionContext.CreatePair();
            _client = client;
            _simulator = new MockHardwareSimulator(server);
        }

        public void Start(Action<MockHardwareSimulator> configure)
        {
            configure(_simulator);
            _simulator.Start();
        }

        public string ConnectionId => _client.ConnectionId;
        public string EndpointDescription => _client.EndpointDescription;
        public PipeReader Input => _client.Input;
        public PipeWriter Output => _client.Output;
        public CancellationToken ConnectionClosed => _client.ConnectionClosed;
        public void Abort(string reason) => _client.Abort(reason);
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { await _simulator.DisposeAsync().ConfigureAwait(false); }
            finally { await _client.DisposeAsync().ConfigureAwait(false); }
        }
    }
}
