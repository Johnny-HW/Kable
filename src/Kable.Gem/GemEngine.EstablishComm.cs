namespace Kable.Gem;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.States;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

public sealed partial class GemEngine
{
    private void StartEstablishCommLoop()
    {
        lock (_lifecycleSync)
        {
            if (!_started || _lifetimeCts is null || _lifetimeCts.IsCancellationRequested || State.IsCommunicating)
            {
                return;
            }

            if (_establishCommCts is not null)
            {
                _ = _establishCommCts.CancelAsync();
                _establishCommCts.Dispose();
                _establishCommCts = null;
            }

            _establishCommCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _establishCommTask = RunEstablishCommLoopAsync(_establishCommCts.Token);
        }
    }

    private void CancelEstablishCommLoop()
    {
        lock (_lifecycleSync)
        {
            if (_establishCommCts is not null)
            {
                _ = _establishCommCts.CancelAsync();
            }
        }
    }

    private async Task RunEstablishCommLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested &&
                   _transport.IsSelected &&
                   State.CommState is GemCommState.WaitCra or GemCommState.WaitDelay)
            {
                if (State.CommState == GemCommState.WaitDelay)
                {
                    TimeSpan delay = State.CommDelay;
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Yield();
                    }

                    State.OnCommDelayElapsed();
                    if (!_transport.IsSelected || State.CommState != GemCommState.WaitCra)
                    {
                        break;
                    }
                }

                if (await TryEstablishCommOnceAsync(ct).ConfigureAwait(false))
                {
                    break;
                }

                _ = State.TriggerCommDelay();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogEstablishCommFailed(_logger, ex);
            }
        }
    }

    private async Task<bool> TryEstablishCommOnceAsync(CancellationToken ct)
    {
        SecsItem body = SecsItem.L(SecsItem.A(_options.ModelName), SecsItem.A(_options.SoftwareRevision));
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                HsmsMessage? reply = await _transport.SendPrimaryAsync(
                    stream: 1,
                    function: 13,
                    body: body,
                    replyExpected: true,
                    ct: ct).ConfigureAwait(false);

                SecsItem? replyBody = reply?.DecodeBody();
                if (replyBody is { Format: SecsItemFormat.List, Count: >= 1 } &&
                    TryReadAckByte(replyBody[0], out byte commAck) &&
                    commAck == 0)
                {
                    State.EstablishComm();
                    return true;
                }

                return false;
            }
            catch (HsmsException ex) when (ex.RejectReason == 4 && attempt < 2)
            {
                // Peer may receive S1F13 immediately after Select.rsp before finishing client-side selection transition.
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or ProtocolViolationException or HsmsException)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryReadAckByte(SecsItem item, out byte ack)
    {
        if (item.Format == SecsItemFormat.Binary && item.Count >= 1)
        {
            ack = item.GetBytes()[0];
            return true;
        }

        if (item.Format == SecsItemFormat.U1 && item.Count == 1)
        {
            ack = item.GetU1();
            return true;
        }

        ack = 0;
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "GEM Establish Communications loop failed unexpectedly.")]
    private static partial void LogEstablishCommFailed(ILogger logger, Exception ex);
}
