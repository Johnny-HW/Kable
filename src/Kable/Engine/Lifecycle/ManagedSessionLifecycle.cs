namespace Kable.Engine.Lifecycle;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;

/// <summary>
/// Thread-safe, idempotent lifecycle coordinator for <see cref="IDeviceSession{TMessage}"/> clients.
/// Serializes connect, disconnect, and asynchronous disposal while supporting both owned sessions and factories.
/// </summary>
public sealed class ManagedSessionLifecycle<TMessage> : IAsyncDisposable
{
    private readonly Func<IDeviceSession<TMessage>>? _sessionFactory;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _disposeSync = new();

    private IDeviceSession<TMessage>? _session;
    private Task? _disposeTask;
    private int _disposed;

    public ManagedSessionLifecycle(IDeviceSession<TMessage> session)
        => _session = session ?? throw new ArgumentNullException(nameof(session));

    public ManagedSessionLifecycle(Func<IDeviceSession<TMessage>> sessionFactory)
        => _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && (Volatile.Read(ref _session)?.IsConnected ?? false);

    public IDeviceSession<TMessage>? CurrentSession => Volatile.Read(ref _session);

    public IDeviceSession<TMessage> RequireSession(string message)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(message))
        {
            throw new ArgumentException("Session disconnected message must not be empty.", nameof(message));
        }

        return Volatile.Read(ref _session) ?? throw new DeviceDisconnectedException(message);
    }

    public async Task ConnectAsync(
        Func<IDeviceSession<TMessage>, CancellationToken, Task>? onConnectedAsync = null,
        Func<Task>? onConnectFailedAsync = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var session = GetOrCreateSession();

            try
            {
                if (!session.IsConnected)
                {
                    await session.StartAsync(ct).ConfigureAwait(false);
                }

                if (onConnectedAsync != null)
                {
                    await onConnectedAsync(session, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                if (onConnectFailedAsync != null)
                {
                    await onConnectFailedAsync().ConfigureAwait(false);
                }

                await CleanupFailedFactorySessionAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            ReleaseGateSafely();
        }
    }

    public async Task DisconnectAsync(
        Func<IDeviceSession<TMessage>, CancellationToken, Task>? onDisconnectingAsync = null,
        CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            await DisconnectCoreAsync(onDisconnectingAsync, ct).ConfigureAwait(false);
        }
        finally
        {
            ReleaseGateSafely();
        }
    }

    public ValueTask DisposeAsync() => DisposeAsync(onDisconnectingAsync: null);

    public ValueTask DisposeAsync(Func<IDeviceSession<TMessage>, CancellationToken, Task>? onDisconnectingAsync)
    {
        Task disposeTask;
        lock (_disposeSync)
        {
            Interlocked.Exchange(ref _disposed, 1);
            disposeTask = _disposeTask ??= DisposeCoreAsync(onDisconnectingAsync);
        }
        return new ValueTask(disposeTask);
    }

    private IDeviceSession<TMessage> GetOrCreateSession()
    {
        if (_session is { } existing)
        {
            return existing;
        }

        var factory = _sessionFactory ?? throw new InvalidOperationException("No session is available.");
        var created = factory.Invoke() ?? throw new InvalidOperationException("Session factory returned null.");
        Volatile.Write(ref _session, created);
        return created;
    }

    private async Task CleanupFailedFactorySessionAsync()
    {
        if (_sessionFactory == null || _session == null)
        {
            return;
        }

        var failedSession = _session;
        Volatile.Write(ref _session, null);
        try
        {
            await failedSession.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException)
        {
            // Ignore expected disconnect/cancel errors while cleaning up a failed session.
        }
        finally
        {
            await failedSession.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task DisposeCoreAsync(Func<IDeviceSession<TMessage>, CancellationToken, Task>? onDisconnectingAsync)
    {
        await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            try
            {
                await DisconnectCoreAsync(onDisconnectingAsync, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException)
            {
                // Ignore expected disconnect/cancel errors during disposal.
            }
            finally
            {
                var session = _session;
                Volatile.Write(ref _session, null);
                if (session != null)
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
        }
    }

    private async Task DisconnectCoreAsync(
        Func<IDeviceSession<TMessage>, CancellationToken, Task>? onDisconnectingAsync,
        CancellationToken ct)
    {
        var session = _session;
        if (session == null)
        {
            return;
        }

        if (onDisconnectingAsync != null)
        {
            await onDisconnectingAsync(session, ct).ConfigureAwait(false);
        }

        await session.StopAsync().ConfigureAwait(false);
        if (_sessionFactory != null)
        {
            Volatile.Write(ref _session, null);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ReleaseGateSafely()
    {
        try
        {
            _lifecycleGate.Release();
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            // DisposeCoreAsync may dispose _lifecycleGate immediately after releasing it.
        }
    }

    private void ThrowIfDisposed()
    {
#if NET7_0_OR_GREATER
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
#else
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(GetType().FullName);
        }
#endif
    }
}
