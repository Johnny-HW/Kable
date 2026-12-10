namespace Kable.OpcUa;

using Kable.OpcUa.Subscriptions;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

public sealed partial class OpcUaClientBridge
{
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly SemaphoreSlim _reconnectSignal = new(0, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<OpcUaValueSubscription> _subscriptions = [];
    private readonly object _lifetime = new();
    private Task? _recovery, _disposal;
    private int _needsReconnect;
    private int _consecutiveBadKeepAlives;
    public Exception? LastRecoveryError { get; private set; }
    internal int ConsecutiveBadKeepAlives => Volatile.Read(ref _consecutiveBadKeepAlives);
    internal Task? RecoveryTask => _recovery;
    internal Func<CancellationToken, Task>? ConnectOverride { get; set; }

    public async Task<OpcUaValueSubscription> SubscribeAsync(IEnumerable<string> nodes, OpcUaSubscriptionOptions? options = null, CancellationToken ct = default)
    {
        using var linked = LinkShutdownToken(ct);
        OpcUaValueSubscription? handle = new(nodes.ToArray(), options ?? new(), RemoveSubscriptionAsync);
        bool gateEntered = false;
        try
        {
            await _sessionGate.WaitAsync(linked.Token).ConfigureAwait(false);
            gateEntered = true;
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
            await ConnectAndRestoreAsync(linked.Token).ConfigureAwait(false);
            await handle.AttachAsync(_session!, linked.Token).ConfigureAwait(false);
            _subscriptions.Add(handle);
            EnsureRecoveryLoopStarted();
            var result = handle;
            handle = null;
            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OpcUaClientBridge] Subscribe failed: {ex.Message}");
            if (handle != null)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await handle.CloseAsync(timeout.Token).ConfigureAwait(false);
                }
                finally { handle.Complete(); }
            }
            throw;
        }
        finally
        {
            if (handle != null)
            {
                // Complete() sets _disposed=1 first so DisposeAsync() completes without re-entering _sessionGate.
                handle.Complete();
                await handle.DisposeAsync().ConfigureAwait(false);
            }
            if (gateEntered) _sessionGate.Release();
        }
    }

    private async Task RemoveSubscriptionAsync(OpcUaValueSubscription handle)
    {
        await _sessionGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _subscriptions.Remove(handle);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await handle.CloseAsync(timeout.Token).ConfigureAwait(false);
        }
        finally { _sessionGate.Release(); }
    }

    private CancellationTokenSource LinkShutdownToken(CancellationToken ct)
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        }
    }

    private async Task ConnectAndRestoreAsync(CancellationToken ct)
    {
        if (IsConnected) return;

        if (ConnectOverride != null)
        {
            await ConnectViaOverrideAsync(ct).ConfigureAwait(false);
            return;
        }

        await ClosePreviousSessionAsync().ConfigureAwait(false);
        DisposeIdentity();
        _configuration ??= await CreateSecurityConfigurationAsync(_security, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var session = await CreateSessionAsync(ct).ConfigureAwait(false);
        _session?.Dispose();
        _session = session;
        _session.KeepAliveInterval = _security.KeepAliveIntervalMs;
        _session.KeepAlive += OnKeepAlive;

        await AttachSubscriptionsAsync(session, ct).ConfigureAwait(false);
        Interlocked.Exchange(ref _consecutiveBadKeepAlives, 0);
        Volatile.Write(ref _needsReconnect, 0);
        LastRecoveryError = null;
    }

    private async Task ConnectViaOverrideAsync(CancellationToken ct)
    {
        try
        {
            await ConnectOverride!(ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _overrideConnected, 1);
            Interlocked.Exchange(ref _consecutiveBadKeepAlives, 0);
            Volatile.Write(ref _needsReconnect, 0);
            LastRecoveryError = null;
        }
        catch
        {
            Interlocked.Exchange(ref _overrideConnected, 0);
            Volatile.Write(ref _needsReconnect, 1);
            throw;
        }
    }

    private async Task<Session> CreateSessionAsync(CancellationToken ct)
    {
#pragma warning disable CS0618
        var application = new ApplicationInstance { ApplicationConfiguration = _configuration };
        await application.CheckApplicationInstanceCertificatesAsync(true, null, ct).ConfigureAwait(false);
        var endpoint = await SelectSecureEndpointAsync(_configuration!, ct).ConfigureAwait(false);
        var configured = new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(_configuration));
        _identity?.Dispose();
        _identity = CreateUserIdentity();
        try
        {
            return await Session.Create(_configuration, configured, false, true, "KableClientSession", _sessionTimeoutMs,
                _identity, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OpcUaClientBridge] Session.Create failed: {ex.Message}");
            DisposeIdentity();
            throw;
        }
#pragma warning restore CS0618
    }

    private async Task AttachSubscriptionsAsync(Session session, CancellationToken ct)
    {
        var attached = new List<OpcUaValueSubscription>(_subscriptions.Count);
        try
        {
            foreach (var subscription in _subscriptions)
            {
                await subscription.AttachAsync(session, ct).ConfigureAwait(false);
                attached.Add(subscription);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OpcUaClientBridge] Attach subscriptions failed: {ex.Message}");
            using var rollbackCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            for (int i = attached.Count - 1; i >= 0; i--)
            {
                await attached[i].DetachFromSessionAsync(rollbackCts.Token).ConfigureAwait(false);
            }
            Volatile.Write(ref _needsReconnect, 1);
            throw;
        }
    }

    private async Task ClosePreviousSessionAsync()
    {
        var previous = _session;
        _session = null;
        if (previous == null) return;
        previous.KeepAlive -= OnKeepAlive;
        try
        {
            using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await previous.CloseAsync(closeTimeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[OpcUaClientBridge] Previous session close ignored during reconnect: {ex.Message}");
        }
        try { previous.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[OpcUaClientBridge] Previous session dispose ignored during reconnect: {ex.Message}");
        }
    }

    private async Task DisposeCoreAsync()
    {
        var errors = new List<Exception>();
        try { await _shutdown.CancelAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        try { if (_recovery != null) await _recovery.ConfigureAwait(false); }
        catch (Exception error) { errors.Add(error); }
        await _sessionGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            foreach (var handle in _subscriptions)
            {
                try { handle.Complete(); } catch (Exception error) { errors.Add(error); }
            }
            _subscriptions.Clear();
            if (_session != null)
            {
                _session.KeepAlive -= OnKeepAlive;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await _session.CloseAsync(timeout.Token).ConfigureAwait(false); }
                catch (Exception error) { errors.Add(error); }
                try { _session.Dispose(); } catch (Exception error) { errors.Add(error); }
                _session = null;
            }
        }
        finally
        {
            try { DisposeIdentity(); }
            finally
            {
                lock (_lifetime) { _shutdown.Dispose(); }
                _reconnectSignal.Dispose();
                _sessionGate.Release();
            }
        }
        if (errors.Count > 0) throw new AggregateException("OPC UA shutdown failed after resource cleanup.", errors);
    }
}
