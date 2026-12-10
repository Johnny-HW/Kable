namespace Kable.SharedMemory.Connections;

using System.IO.Pipes;
using Kable.Core;
using Kable.SharedMemory.Memory;

/// <summary>Accepts one UI at a time without owning or restarting the physical device session.</summary>
public sealed partial class SharedMemoryServerListener : IConnectionListener
{
    private readonly string _channelName;
    private readonly int _capacity;
    private readonly int _handshakeTimeoutMs;
    private readonly EventWaitHandle _owner;
    private readonly SemaphoreSlim _acceptGate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopped;
    private readonly object _sync = new();
    private SharedMemoryConnectionContext? _active;
    private Task? _disposeTask;
    private bool _stopRequested;

    public SharedMemoryServerListener(string channelName, int bufferCapacityPowerOfTwo = 64 * 1024,
        int handshakeTimeoutMs = 5000)
    {
        SharedMemoryCompat.ThrowIfNullOrWhiteSpace(channelName, nameof(channelName));
        SharedMemoryCompat.ThrowIfNegativeOrZero(handshakeTimeoutMs, nameof(handshakeTimeoutMs));
        if (bufferCapacityPowerOfTwo <= 0 || (bufferCapacityPowerOfTwo & (bufferCapacityPowerOfTwo - 1)) != 0)
            throw new ArgumentException("Capacity must be a positive power of two.", nameof(bufferCapacityPowerOfTwo));
        _channelName = channelName;
        _capacity = bufferCapacityPowerOfTwo;
        _handshakeTimeoutMs = handshakeTimeoutMs;
        _stopped = _stop.Token;
        _owner = new EventWaitHandle(false, EventResetMode.ManualReset,
            SharedMemoryHandshake.ControlName(channelName) + ".owner", out bool created);
        if (!created)
        {
            _owner.Dispose();
            _stop.Dispose();
            throw new IOException("A shared memory listener already owns this logical channel.");
        }
    }

    public async ValueTask<IConnectionContext> AcceptAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopped);
        await _acceptGate.WaitAsync(linked.Token).ConfigureAwait(false);
        NamedPipeServerStream? pipe = null;
        SharedMemoryRingBuffer? inbound = null;
        SharedMemoryRingBuffer? outbound = null;
        SharedMemoryConnectionContext? context = null;
        CancellationTokenSource? handshake = null;
        try
        {
            if (_active != null)
            {
                await WaitForPreviousClosedAsync(_active, linked.Token).ConfigureAwait(false);
                await _active.DisposeAsync().ConfigureAwait(false);
                _active = null;
            }
            linked.Token.ThrowIfCancellationRequested();
            pipe = new NamedPipeServerStream(SharedMemoryHandshake.ControlName(_channelName), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, CreatePipeOptions());
#if NETSTANDARD2_0
            using (linked.Token.Register(static state => ((NamedPipeServerStream)state!).Dispose(), pipe))
                await pipe.WaitForConnectionAsync(linked.Token).ConfigureAwait(false);
#else
            await pipe.WaitForConnectionAsync(linked.Token).ConfigureAwait(false);
#endif
            handshake = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
            handshake.CancelAfter(_handshakeTimeoutMs);
            await SharedMemoryHandshake.ReadRequestAsync(pipe, handshake.Token).ConfigureAwait(false);
            Guid generation = Guid.NewGuid();
            string sessionName = SharedMemoryHandshake.SessionName(_channelName, generation);
            (inbound, outbound) = SharedMemoryTransport.CreateServerRings(sessionName, _capacity);
            await SharedMemoryHandshake.WriteReplyAsync(pipe, generation, handshake.Token).ConfigureAwait(false);
            await SharedMemoryHandshake.ReadAckAsync(pipe, handshake.Token).ConfigureAwait(false);

            context = new SharedMemoryConnectionContext(inbound, outbound, $"SharedMemory:Server:{sessionName}", pipe, generation);
            lock (_sync)
            {
                linked.Token.ThrowIfCancellationRequested();
                _active = context;
            }
            return context;
        }
        catch (Exception error)
        {
            if (context != null) await context.DisposeAsync().ConfigureAwait(false);
            else
            {
#if !NETSTANDARD2_0
                if (pipe != null) await pipe.DisposeAsync().ConfigureAwait(false);
#else
                pipe?.Dispose();
#endif
                outbound?.Dispose();
                inbound?.Dispose();
            }
            ThrowMappedAcceptError(error, handshake?.IsCancellationRequested == true, linked.Token);
            throw;
        }
        finally { handshake?.Dispose(); _acceptGate.Release(); }
    }

    private static PipeOptions CreatePipeOptions()
    {
        var pipeOptions = PipeOptions.Asynchronous;
#if NETCOREAPP2_1_OR_GREATER || NET5_0_OR_GREATER
        pipeOptions |= PipeOptions.CurrentUserOnly;
#endif
        return pipeOptions;
    }

    private static void ThrowMappedAcceptError(Exception error, bool handshakeTimedOut, CancellationToken linkedToken)
    {
        linkedToken.ThrowIfCancellationRequested();
        if (error is OperationCanceledException && handshakeTimedOut)
            throw new TimeoutException("The shared memory handshake timed out.", error);
    }

    private static async Task WaitForPreviousClosedAsync(SharedMemoryConnectionContext active, CancellationToken ct)
    {
        try
        {
#if NET6_0_OR_GREATER
            await Task.Delay(Timeout.Infinite, active.ConnectionClosed).WaitAsync(ct).ConfigureAwait(false);
#else
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(active.ConnectionClosed, ct);
            await Task.Delay(Timeout.Infinite, wait.Token).ConfigureAwait(false);
#endif
        }
        catch (OperationCanceledException) when (active.ConnectionClosed.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The previous UI closed; its generation can now be released.
        }
    }
}
