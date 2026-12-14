namespace Kable.Tests.Cases.Exceptions;

using System;
using Kable.Exceptions;
using Kable.Localization;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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

        kableEx.ErrorCode.ShouldBe(KableErrorCode.ConnectionFailed);
        disconnected.ErrorCode.ShouldBe(KableErrorCode.DeviceDisconnected);
        protocol.ErrorCode.ShouldBe(KableErrorCode.ProtocolViolation);
        alarmOverflow.ErrorCode.ShouldBe(KableErrorCode.BufferOverflow);
        telemetryOverflow.ErrorCode.ShouldBe(KableErrorCode.BufferOverflow);
        timeout.ErrorCode.ShouldBe(KableErrorCode.DeviceTimeout);

        string.IsNullOrWhiteSpace(kableEx.GetLocalizedMessage()).ShouldBeFalse();
        string.IsNullOrWhiteSpace(timeout.GetLocalizedMessage()).ShouldBeFalse();
        timeout.ShouldBeAssignableTo<TimeoutException>();
    }

    [Fact]
    public void DeviceTimeoutException_PreservesInnerExceptionAndContext()
    {
        var inner = new OperationCanceledException("deadline elapsed");
        var ex = new DeviceTimeoutException("Modbus:Unit1", TimeSpan.FromMilliseconds(250), inner);

        ex.InnerException.ShouldBeSameAs(inner);
        ex.Command.ShouldBe("Modbus:Unit1");
        ex.Timeout.ShouldBe(TimeSpan.FromMilliseconds(250));
        ((IKableError)ex).ErrorCode.ShouldBe(KableErrorCode.DeviceTimeout);
    }
}
