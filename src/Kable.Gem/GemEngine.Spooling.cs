namespace Kable.Gem;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Gem.States;
using Kable.Hsms.Secs2;

public sealed partial class GemEngine
{
    private async Task<bool> SendOrSpoolAsync(
        byte stream,
        byte function,
        SecsItem? body,
        bool replyExpected,
        CancellationToken ct)
    {
        bool canSendDirectly = _transport.IsSelected &&
                               State.IsCommunicating &&
                               State.IsOnline &&
                               State.SpoolState == GemSpoolState.Inactive;

        if (canSendDirectly)
        {
            try
            {
                _ = await _transport.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or TimeoutException or IOException or ObjectDisposedException)
            {
                if (ex is DeviceDisconnectedException or IOException)
                {
                    State.OnTransportDisconnected();
                }
            }
        }

        bool shouldAttemptSpool = !_transport.IsSelected ||
                                  !State.IsCommunicating ||
                                  State.SpoolState != GemSpoolState.Inactive;

        if (shouldAttemptSpool && Spooling.ShouldSpool(stream, function))
        {
            return await Spooling.EnqueueSpoolMessageAsync(stream, function, body, replyExpected, ct)
                .ConfigureAwait(false);
        }

        return false;
    }

    private async Task<bool> TransmitSpoolRecordAsync(GemSpoolRecord record, CancellationToken ct)
    {
        if (!_transport.IsSelected || !State.IsCommunicating)
        {
            return false;
        }

        SecsItem? body = record.Body.IsEmpty ? null : Secs2Decoder.Decode(record.Body);
        try
        {
            _ = await _transport.SendPrimaryAsync(
                record.Stream,
                record.Function,
                body,
                record.ReplyExpected,
                ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or TimeoutException or IOException or ObjectDisposedException)
        {
            return false;
        }
    }
}
