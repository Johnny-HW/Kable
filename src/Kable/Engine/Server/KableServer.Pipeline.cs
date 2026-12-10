namespace Kable.Engine;

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public sealed partial class KableServer<TMessage>
{
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Disposes unstarted session if registration or ClientConnected fails before RunSessionPipelineAsync takes ownership.")]
    private async Task RunAcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener!;
        while (!ct.IsCancellationRequested)
        {
            IConnectionContext context;
            try { context = await listener.AcceptAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested) { break; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceError("KableServer listener failed: {0}", error);
                // A failed listener cannot safely keep advertising a running server.
                _ = StopAsync(ct: CancellationToken.None);
                break;
            }

            try
            {
                if (ct.IsCancellationRequested || _registry.Count >= _options.MaxConnections)
                {
                    context.Abort("Server stopped or connection limit reached");
                    await context.DisposeAsync().ConfigureAwait(false);
                    continue;
                }
                var codec = _codecFactory() ?? throw new InvalidOperationException("Codec factory returned null.");
                KableServerSession<TMessage>? session = new KableServerSession<TMessage>(context, codec, _options.SessionQueueCapacity);
                try
                {
                    if (!_registry.TryAdd(session))
                    {
                        continue;
                    }
                    SafeInvoke(ClientConnected, new ServerSessionEventArgs<TMessage>(session));
                    var started = session;
                    session = null;
                    _ = RunSessionPipelineAsync(started);
                }
                finally
                {
                    if (session != null)
                    {
                        _registry.TryRemove(session.ConnectionId, out _);
                        await session.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceError("KableServer could not initialize connection: {0}", error);
                try
                {
                    context.Abort("Session initialization failed");
                    await context.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup) when (cleanup is not OutOfMemoryException)
                {
                    Trace.TraceError("Connection cleanup failed: {0}", cleanup);
                }
            }
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "RunSessionPipelineAsync takes ownership of the accepted session and disposes it on pipeline exit.")]
    private async Task RunSessionPipelineAsync(KableServerSession<TMessage> session)
    {
        await Task.Yield();
        var send = session.RunSendLoopAsync();
        var receive = RunSessionReceiveLoopAsync(session);
        string reason = "Session pipeline completed";
        try
        {
            var first = await Task.WhenAny(send, receive).ConfigureAwait(false);
            await first.ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            reason = error.Message;
            Trace.TraceError("KableServer session {0} failed: {1}", session.ConnectionId, error);
        }
        finally
        {
            try { session.Disconnect(reason); }
            catch (Exception error) when (error is not OutOfMemoryException) { Trace.TraceError("Session abort failed: {0}", error); }
            try { await Task.WhenAll(send, receive).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException) { Trace.TraceInformation("Session loops ended: {0}", error.Message); }
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException) { Trace.TraceError("Session cleanup failed: {0}", error); }
            _registry.TryRemove(session.ConnectionId, out _);
            SafeInvoke(ClientDisconnected, new ServerSessionEventArgs<TMessage>(session, reason));
            session.MarkCompleted();
        }
    }

    private async Task RunSessionReceiveLoopAsync(KableServerSession<TMessage> session)
    {
        var reader = session.ConnectionContext.Input;
        var codec = session.Codec;
        try
        {
            while (!session.SessionClosed.IsCancellationRequested)
            {
                var result = await reader.ReadAsync(session.SessionClosed).ConfigureAwait(false);
                var buffer = result.Buffer;
                while (!buffer.IsEmpty)
                {
                    long before = buffer.Length;
                    bool decoded = codec.TryDecode(ref buffer, out var message);
                    if (decoded)
                    {
                        if (buffer.Length >= before) throw new InvalidOperationException("Decoder made no progress.");
                        SafeInvoke(MessageReceived, new ServerMessageReceivedEventArgs<TMessage>(session, message));
                    }
                    else if (buffer.Length >= before) break;
                }
                reader.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted || result.IsCanceled) break;
            }
        }
        catch (OperationCanceledException) when (session.SessionClosed.IsCancellationRequested) { }
    }
}
