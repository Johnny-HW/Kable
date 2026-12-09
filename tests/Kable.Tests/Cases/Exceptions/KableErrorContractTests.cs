namespace Kable.Tests.Cases.Exceptions;

using System;
using Kable.Exceptions;
using Kable.Localization;
using Xunit;

public sealed class KableErrorContractTests
{
    [Fact]
    public void KableExceptions_ImplementIKableError_WithExpectedErrorCodes()
    {
        IKableError kableEx = new KableException(KableErrorCode.ConnectionFailed, "fail");
        IKableError disconnected = new DeviceDisconnectedException("lost");
        IKableError protocol = new ProtocolViolationException("bad frame");
        IKableError alarmOverflow = new AlarmBufferOverflowException("full");
        IKableError telemetryOverflow = new TelemetryBufferOverflowException("full");
        IKableError timeout = new DeviceTimeoutException("PING", TimeSpan.FromSeconds(2));

        Assert.Equal(KableErrorCode.ConnectionFailed, kableEx.ErrorCode);
        Assert.Equal(KableErrorCode.DeviceDisconnected, disconnected.ErrorCode);
        Assert.Equal(KableErrorCode.ProtocolViolation, protocol.ErrorCode);
        Assert.Equal(KableErrorCode.BufferOverflow, alarmOverflow.ErrorCode);
        Assert.Equal(KableErrorCode.BufferOverflow, telemetryOverflow.ErrorCode);
        Assert.Equal(KableErrorCode.DeviceTimeout, timeout.ErrorCode);

        Assert.False(string.IsNullOrWhiteSpace(kableEx.GetLocalizedMessage()));
        Assert.False(string.IsNullOrWhiteSpace(timeout.GetLocalizedMessage()));
        Assert.IsAssignableFrom<TimeoutException>(timeout);
    }

    [Fact]
    public void DeviceTimeoutException_PreservesInnerExceptionAndContext()
    {
        var inner = new OperationCanceledException("deadline elapsed");
        var ex = new DeviceTimeoutException("Modbus:Unit1", TimeSpan.FromMilliseconds(250), inner);

        Assert.Same(inner, ex.InnerException);
        Assert.Equal("Modbus:Unit1", ex.Command);
        Assert.Equal(TimeSpan.FromMilliseconds(250), ex.Timeout);
        Assert.Equal(KableErrorCode.DeviceTimeout, ((IKableError)ex).ErrorCode);
    }
}
