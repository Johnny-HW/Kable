using System;
using System.Globalization;
using Kable.Exceptions;
using Kable.Localization;
using Xunit;

namespace Kable.Tests.Cases.Localization;

public sealed class KableLocalizationTests
{
    [Theory]
    [InlineData("en-US", "Command 'READ' timed out after 3000ms", null, null, null)]
    [InlineData("ko-KR", "명령어 'READ'이(가) 3000ms 동안 응답이 없어 시간 초과되었습니다", KableErrorCode.DeviceDisconnected, null, "하드웨어 연결이 끊어졌습니다")]
    [InlineData("zh-CN", "命令 'READ' 在 3000ms 后响应超时", KableErrorCode.ProtocolViolation, "Invalid header", "发生协议违规: Invalid header")]
    [InlineData("zh-TW", "指令 'READ' 在 3000ms 後回應逾時", KableErrorCode.DeviceDisconnected, null, "硬體連線已中斷")]
    [InlineData("ja-JP", "コマンド 'READ' の応答が 3000ms 待機後にタイムアウトしました", KableErrorCode.DeviceDisconnected, null, "ハードウェア接続が切断されました")]
    [InlineData("de-DE", "Befehl 'READ' hat nach 3000ms eine Zeitüberschreitung verursacht", KableErrorCode.DeviceDisconnected, null, "Hardware-Verbindung wurde getrennt")]
    [InlineData("fr-FR", "La commande 'READ' a expiré après 3000ms", KableErrorCode.DeviceDisconnected, null, "La connexion matérielle a été interrompue")]
    [InlineData("es-ES", "El comando 'READ' agotó el tiempo de espera tras 3000ms", KableErrorCode.DeviceDisconnected, null, "La conexión de hardware se ha desconectado")]
    public void Localizer_ShouldTranslateErrorMessagesByCulture(
        string culture,
        string expectedTimeoutMessage,
        KableErrorCode? secondaryCode,
        string? secondaryArg,
        string? expectedSecondaryMessage)
    {
        var localizer = KableLocalizer.Instance;
        localizer.SetCulture(new CultureInfo(culture));

        var msg = localizer.GetErrorMessage(KableErrorCode.DeviceTimeout, "READ", 3000);
        Assert.Contains(expectedTimeoutMessage, msg);

        if (secondaryCode is { } code && expectedSecondaryMessage is not null)
        {
            var secondaryMsg = secondaryArg is null
                ? localizer.GetErrorMessage(code)
                : localizer.GetErrorMessage(code, secondaryArg);
            Assert.Contains(expectedSecondaryMessage, secondaryMsg);
        }
    }

    [Theory]
    [InlineData("ko-KR", "💬 수시 명령 통신 (Aperiodic)", "순번(#)", "수동 명령 전송")]
    [InlineData("en-US", "💬 Aperiodic Commands", "#", "Send Manual Command")]
    [InlineData("es-ES", "💬 Comandos Aperiódicos", "#", "Enviar Comando Manual")]
    public void Localizer_ShouldTranslateUiStringsDynamicallyAcrossLanguages(
        string culture,
        string expectedHeader,
        string expectedSeqCol,
        string expectedSendButton)
    {
        var localizer = KableLocalizer.Instance;
        localizer.SetCulture(new CultureInfo(culture));

        Assert.Equal(expectedHeader, localizer.GetString("Header_CommandConsole"));
        Assert.Equal(expectedSeqCol, localizer.GetString("Col_Seq"));
        Assert.Equal(expectedSendButton, localizer.GetString("Btn_SendManual"));
    }

    [Fact]
    public void LocalizedException_ReturnsLocalizedMessage()
    {
        var localizer = KableLocalizer.Instance;
        localizer.SetCulture(new CultureInfo("ko-KR"));

        var ex = new DeviceTimeoutException("LP_A", TimeSpan.FromSeconds(3));
        Assert.Equal(KableErrorCode.DeviceTimeout, ex.ErrorCode);
        Assert.Equal("LP_A", ex.Command);
        Assert.Equal(TimeSpan.FromSeconds(3), ex.Timeout);

        var localized = ex.GetLocalizedMessage();
        Assert.Contains("명령어 'LP_A'이(가) 3000ms 동안 응답이 없어 시간 초과되었습니다", localized);
    }
}
