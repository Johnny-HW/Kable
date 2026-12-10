namespace Kable.Transport.Ipc;

using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public sealed class IpcNamedPipeServerListener : IConnectionListener
{
    private readonly string _pipeName;
    private readonly bool _currentUserOnly;
    private NamedPipeServerStream? _currentServerStream;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _acceptSync = new();
    private bool _stopped;
    private bool _disposeRequested;
    private bool _sourceDisposed;

    public IpcNamedPipeServerListener(string pipeName)
        : this(pipeName, currentUserOnly: true)
    {
    }

    public IpcNamedPipeServerListener(string pipeName, bool currentUserOnly)
    {
        _pipeName = pipeName;
        _currentUserOnly = currentUserOnly;
    }

    public async ValueTask<IConnectionContext> AcceptAsync(CancellationToken ct = default)
    {
        var pipeOptions = PipeOptions.Asynchronous;
#if NET8_0_OR_GREATER
        if (_currentUserOnly)
        {
            pipeOptions |= PipeOptions.CurrentUserOnly;
        }
#endif
        NamedPipeServerStream? serverStream = new(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            pipeOptions);

        try
        {
            lock (_acceptSync)
            {
                if (_stopped) throw new OperationCanceledException("Listener stopped.");
                if (_currentServerStream != null) throw new InvalidOperationException("An accept is already pending.");
                _currentServerStream = serverStream;
            }
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            await WaitForClientConnectionAsync(serverStream, linkedCts.Token).ConfigureAwait(false);
            // Registration is disposed before ownership handoff so late cancellation cannot dispose the returned stream.
            lock (_acceptSync)
            {
                linkedCts.Token.ThrowIfCancellationRequested();
                if (_stopped) throw new OperationCanceledException("Listener stopped.");
                _currentServerStream = null; // Ownership passes to the returned context.
            }
            var result = new IpcNamedPipeConnectionContext(serverStream, _pipeName);
            serverStream = null;
            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[IpcNamedPipeServerListener] AcceptAsync failed: {ex.Message}");
            throw;
        }
        finally
        {
            lock (_acceptSync)
            {
                if (ReferenceEquals(_currentServerStream, serverStream)) _currentServerStream = null;
                DisposeStoppedSource();
            }
            if (serverStream != null)
            {
#if !NETSTANDARD2_0
                await serverStream.DisposeAsync().ConfigureAwait(false);
#else
                serverStream.Dispose();
#endif
            }
        }
    }

    private static async Task WaitForClientConnectionAsync(NamedPipeServerStream serverStream, CancellationToken token)
    {
#if NETSTANDARD2_0
        using (token.Register(() => serverStream.Dispose()))
        {
            try
            {
                await serverStream.WaitForConnectionAsync(token).ConfigureAwait(false);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
        }
#else
        try
        {
            await serverStream.WaitForConnectionAsync(token).ConfigureAwait(false);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
#endif
    }

    public void Stop()
    {
        lock (_acceptSync)
        {
            if (_stopped) return;
            _stopped = true;
            _cts.Cancel();
            _currentServerStream?.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        lock (_acceptSync)
        {
            _disposeRequested = true;
            DisposeStoppedSource();
        }
        return default;
    }

    private void DisposeStoppedSource()
    {
        if (_disposeRequested && _currentServerStream == null && !_sourceDisposed)
        {
            _sourceDisposed = true;
            _cts.Dispose();
        }
    }
}
