namespace Kable.Hsms.Secs1;

using System;
using Kable.Hsms.Protocol;
using Microsoft.Extensions.Logging;

internal static partial class Secs1Log
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "SECS-I protocol loop stopped.")]
    public static partial void ProtocolLoopStopped(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SECS-I protocol loop faulted.")]
    public static partial void ProtocolLoopFaulted(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled exception in Secs1Session PrimaryMessageReceived subscriber for {Message}.")]
    public static partial void SubscriberException(ILogger logger, Exception ex, HsmsMessage message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring unmatched SECS-I secondary message {Message}.")]
    public static partial void UnmatchedSecondary(ILogger logger, HsmsMessage message);
}
