namespace Kable.ConfigStudio.ViewModels;

using System;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Wpf.Models;

public partial class MainViewModel
{
    [RelayCommand]
    public async Task RunMockSimulationAsync()
    {
        TestStatus = "🔬 [오프라인 시뮬레이션] 가상 루프백 패킷 검증 중...";
        TestResultColor = "#89B4FA";
        TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] {Profile.Transport} 시뮬레이션 프레임 인코딩/디코딩 테스트"));

        await Task.Delay(100);

        if (Profile.Transport == TransportType.ModbusTcp)
        {
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] MBAP Header 생성 (UnitId={Profile.ModbusUnitId})"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] TX: [00 01 00 00 00 06 {Profile.ModbusUnitId:X2} 03 {Profile.ModbusTestRegister >> 8:X2} {Profile.ModbusTestRegister & 0xFF:X2} 00 02]"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] RX: [00 01 00 00 00 07 {Profile.ModbusUnitId:X2} 03 04 04 D2 16 2E] (Mock Regs: [1234, 5678])"));
            TestStatus = "🔷 [MOCK 성공] Modbus-TCP FC03 코덱 규격 검증 완료 (가상 루프백)";
        }
        else if (Profile.Transport == TransportType.MelsecSlmp)
        {
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] SLMP 3E Binary 프레임 빌드 (Net={Profile.MelsecNetworkNo}, PC={Profile.MelsecPcNo}, Dev={Profile.MelsecDevice})"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] TX: [50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 E8 03 00 A8 02 00]"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] RX: [D0 00 00 FF FF 03 00 06 00 00 00 D2 04 2E 16] (EndCode: 0000 OK)"));
            TestStatus = "🔷 [MOCK 성공] 미쓰비시 SLMP 3E 코덱 규격 검증 완료 (가상 루프백)";
        }
        else if (Profile.Transport == TransportType.Mqtt)
        {
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] MQTT Publish 패킷 구성: ClientId='{Profile.MqttClientId}', Topic='{Profile.MqttTopicPrefix}/test'"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] Payload: {{\"client\":\"{Profile.MqttClientId}\",\"value\":100.0}}"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] PUBACK 시뮬레이션 수신 완료"));
            TestStatus = "🔷 [MOCK 성공] MQTT 텔레메트리 직렬화 규격 검증 완료 (가상 루프백)";
        }
        else if (Profile.Transport == TransportType.OpcUa)
        {
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] OPC UA ReadRequest 구성: NodeId='{Profile.OpcNodeId}'"));
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] ReadResponse: StatusCode=Good, Value='NORMAL_OPERATING'"));
            TestStatus = "🔷 [MOCK 성공] OPC UA 노드 데이터 모델 규격 검증 완료 (가상 루프백)";
        }
        else
        {
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [MOCK] {Profile.Transport} 기본 프레임 에코 시뮬레이션 성공"));
            TestStatus = string.Create(CultureInfo.InvariantCulture, $"🔷 [MOCK 성공] {Profile.Transport} 가상 루프백 테스트 완료");
        }

        var cmdTx = Encoding.UTF8.GetBytes($"READ_CONFIG {Profile.DeviceName}");
        Terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "REQ_CFG", cmdTx, $"READ_CONFIG {Profile.DeviceName}", TimeSpan.Zero, LogLevel.Information, Profile.DeviceName));

        string configData = string.Create(CultureInfo.InvariantCulture, $"CONFIG_DATA STATUS=READY;BAUD={Profile.BaudRate}");
        var cmdRx = Encoding.UTF8.GetBytes(configData);
        Terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.AperiodicCommand,
            "RESP_CFG", cmdRx, configData, TimeSpan.FromMilliseconds(12.4), LogLevel.Information, Profile.DeviceName));

        var telBytes1 = Encoding.UTF8.GetBytes("TEMP: 24.8 C");
        Terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Chamber_Temperature", telBytes1, "24.8", TimeSpan.FromMilliseconds(1.2), LogLevel.Information, Profile.DeviceName));

        var telBytes2 = Encoding.UTF8.GetBytes("PRESS: 101.3 kPa");
        Terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Line_Pressure", telBytes2, "101.3", TimeSpan.FromMilliseconds(1.1), LogLevel.Information, Profile.DeviceName));

        var almBytes = Encoding.UTF8.GetBytes("ALM_001: TEMPERATURE_HIGH_WARNING");
        Terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_OVERTEMP", almBytes, "Chamber temperature high threshold warning (24.8C)", TimeSpan.Zero, LogLevel.Warning, Profile.DeviceName));

        TestResultColor = "#89B4FA";
    }

    [RelayCommand]
    public void UpdateTomlPreview()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Kable Communication Configuration");
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Generated by Kable.ConfigStudio on {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine("[device]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"name = \"{Profile.DeviceName}\"");
        sb.AppendLine(CultureInfo.InvariantCulture, $"description = \"{Profile.Description}\"");
        sb.AppendLine();
        sb.AppendLine("[transport]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"type = \"{Profile.Transport}\"");

        switch (Profile.Transport)
        {
            case TransportType.Serial:
                sb.AppendLine(CultureInfo.InvariantCulture, $"port_name = \"{Profile.PortName}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"baud_rate = {Profile.BaudRate}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"data_bits = {Profile.DataBits}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"parity = \"{Profile.Parity}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"stop_bits = \"{Profile.StopBits}\"");
                break;

            case TransportType.Tcp:
                sb.AppendLine(CultureInfo.InvariantCulture, $"host = \"{Profile.HostIp}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"port = {Profile.TcpPort}");
                break;

            case TransportType.NamedPipe:
                sb.AppendLine(CultureInfo.InvariantCulture, $"pipe_name = \"{Profile.PipeName}\"");
                break;

            case TransportType.ModbusTcp:
                sb.AppendLine(CultureInfo.InvariantCulture, $"host = \"{Profile.HostIp}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"port = {Profile.TcpPort}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"default_unit_id = {Profile.ModbusUnitId}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"test_register = {Profile.ModbusTestRegister}");
                break;

            case TransportType.MelsecSlmp:
                sb.AppendLine(CultureInfo.InvariantCulture, $"host = \"{Profile.HostIp}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"port = {Profile.TcpPort}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"network_no = {Profile.MelsecNetworkNo}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"pc_no = {Profile.MelsecPcNo}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"default_device = \"{Profile.MelsecDevice}\"");
                break;

            case TransportType.Mqtt:
                sb.AppendLine(CultureInfo.InvariantCulture, $"host = \"{Profile.HostIp}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"port = {Profile.TcpPort}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"client_id = \"{Profile.MqttClientId}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"topic_prefix = \"{Profile.MqttTopicPrefix}\"");
                break;

            case TransportType.OpcUa:
                sb.AppendLine(CultureInfo.InvariantCulture, $"endpoint_url = \"{Profile.OpcEndpointUrl}\"");
                sb.AppendLine(CultureInfo.InvariantCulture, $"node_id = \"{Profile.OpcNodeId}\"");
                sb.AppendLine("auto_accept_certificates = false");
                break;
        }

        sb.AppendLine();
        sb.AppendLine("[protocol]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"codec = \"{Profile.Codec}\"");
        sb.AppendLine(CultureInfo.InvariantCulture, $"router = \"{Profile.Router}\"");
        sb.AppendLine(CultureInfo.InvariantCulture, $"timeout_ms = {Profile.TimeoutMs}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"heartbeat_interval_ms = {Profile.HeartbeatIntervalMs}");

        GeneratedTomlPreview = sb.ToString();

        string safeStructPrefix = SanitizeCSharpIdentifier(Profile.DeviceName);
        var csSb = new StringBuilder();
        csSb.AppendLine("// <auto-generated>");
        csSb.AppendLine("// Kable Zero-GC Hotpath Driver Implementation");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"// Generated for device: {Profile.DeviceName} on {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        csSb.AppendLine("// </auto-generated>");
        csSb.AppendLine("using System;");
        csSb.AppendLine("using System.Buffers;");
        csSb.AppendLine("using System.Runtime.CompilerServices;");
        csSb.AppendLine("using System.Runtime.InteropServices;");
        csSb.AppendLine("using Kable.Core;");
        csSb.AppendLine();
        csSb.AppendLine("namespace Kable.Generated.HardwareDrivers;");
        csSb.AppendLine();
        csSb.AppendLine("/// <summary>");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"/// High-speed Zero-GC codec for {Profile.DeviceName}");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"/// Transport: {Profile.Transport} | Codec: {Profile.Codec}");
        csSb.AppendLine("/// </summary>");
        csSb.AppendLine("[StructLayout(LayoutKind.Sequential, Pack = 1)]");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"public readonly struct {safeStructPrefix}TelemetryPacket");
        csSb.AppendLine("{");
        csSb.AppendLine("    public readonly ushort Preamble;    // 0xAA55");
        csSb.AppendLine("    public readonly byte   Sequence;    // 0..255");
        csSb.AppendLine("    public readonly float  ChamberTemp; // °C");
        csSb.AppendLine("    public readonly float  LinePress;   // kPa");
        csSb.AppendLine("    public readonly float  FlowRate;    // mL/min");
        csSb.AppendLine("    public readonly ushort Crc16;       // CCITT-16");
        csSb.AppendLine();
        csSb.AppendLine("    [MethodImpl(MethodImplOptions.AggressiveInlining)]");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"    public static bool TryDecode(ReadOnlySpan<byte> source, out {safeStructPrefix}TelemetryPacket packet)");
        csSb.AppendLine("    {");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"        if (source.Length < Unsafe.SizeOf<{safeStructPrefix}TelemetryPacket>())");
        csSb.AppendLine("        {");
        csSb.AppendLine("            packet = default;");
        csSb.AppendLine("            return false;");
        csSb.AppendLine("        }");
        csSb.AppendLine(CultureInfo.InvariantCulture, $"        packet = MemoryMarshal.Read<{safeStructPrefix}TelemetryPacket>(source);");
        csSb.AppendLine("        return packet.Preamble == 0xAA55;");
        csSb.AppendLine("    }");
        csSb.AppendLine("}");
        GeneratedCSharpPreview = csSb.ToString();
    }

    [RelayCommand]
    public async Task SaveToFileAsync()
    {
        UpdateTomlPreview();

        try
        {
            string rawName = Profile.DeviceName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawName))
            {
                TestStatus = "⚠️ 저장 실패: 장치 이름(DeviceName)이 비어있습니다.";
                TestResultColor = "#F9E2AF";
                return;
            }

            string filePath = await _fileService.SaveGeneratedDriverAsync(rawName, GeneratedCSharpPreview);

            TestStatus = $"💾 C# 드라이버 구조체 파일 저장 완료: {filePath}";
            TestResultColor = "#A6E3A1";
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [SAVE] C# Zero-GC 구조체 파일 기록 완료: {filePath}"));
        }
        catch (Exception ex)
        {
            TestStatus = $"🔴 저장 실패: {ex.Message}";
            TestResultColor = "#F38BA8";
            TraceLog.Add(string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [SAVE 오류] {ex.Message}"));
        }
    }

    internal static string SanitizeCSharpIdentifier(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return "KableDevice";
        }

        var sb = new StringBuilder(rawName.Length);
        bool capitalizeNext = true;
        foreach (char ch in rawName)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(capitalizeNext ? char.ToUpperInvariant(ch) : ch);
                capitalizeNext = false;
            }
            else
            {
                capitalizeNext = true;
            }
        }

        if (sb.Length == 0)
        {
            return "KableDevice";
        }

        if (char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }
}
