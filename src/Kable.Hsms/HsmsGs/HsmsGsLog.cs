namespace Kable.Hsms.HsmsGs;

using System;
using Kable.Hsms.Protocol;
using Microsoft.Extensions.Logging;

internal static partial class HsmsGsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "HSMS-GS receive loop stopped.")]
    public static partial void ReceiveLoopStopped(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "HSMS-GS receive loop faulted.")]
    public static partial void ReceiveLoopFaulted(ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Unhandled exception in HSMS-GS PrimaryMessageReceived subscriber for SessionId={SessionId}, {Message}.")]
    public static partial void SubscriberException(ILogger logger, Exception ex, ushort sessionId, HsmsMessage message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring unmatched HSMS-GS secondary message SessionId={SessionId}, {Message}.")]
    public static partial void UnmatchedSecondary(ILogger logger, ushort sessionId, HsmsMessage message);
}
