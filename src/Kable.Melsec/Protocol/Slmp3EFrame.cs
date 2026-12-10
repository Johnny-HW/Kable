namespace Kable.Melsec.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>
/// SLMP / MC Protocol 3E &amp; 4E 바이너리 프레임
/// </summary>
public sealed class Slmp3EFrame
{
    public ushort Subheader { get; }          // 3E: 0x0050/0x00D0, 4E: 0x0054/0x00D4
    public ushort SerialNo { get; }           // 4E 전용 요청/응답 매칭 시리얼 번호 (3E는 0)
    public ushort Reserved { get; }           // 4E 전용 고정 예약 필드 (0x0000)
    public byte NetworkNo { get; }            // 보통 0x00
    public byte PcNo { get; }                 // 보통 0xFF
    public ushort DestModuleIo { get; }       // 보통 0x03FF
    public byte DestModuleStation { get; }    // 보통 0x00

    public ushort MonitoringTimer { get; }    // 요청 시: CPU 대기 시간 (단위: 250ms), 응답 시: EndCode(종료 코드)
    public ushort Command { get; }            // 0x0401 (Read), 0x1401 (Write)
    public ushort Subcommand { get; }         // 0x0000/0x0001 (QnA Word/Bit), 0x0002/0x0003 (iQ-R Word/Bit)
    public ReadOnlyMemory<byte> Data { get; }

    public bool Is4E => Subheader is SlmpFrameCodecHelper.Request4ESubheader or SlmpFrameCodecHelper.Response4ESubheader;
    public bool IsRequest => Subheader is SlmpFrameCodecHelper.Request3ESubheader or SlmpFrameCodecHelper.Request4ESubheader;
    public bool IsResponse => Subheader is SlmpFrameCodecHelper.Response3ESubheader or SlmpFrameCodecHelper.Response4ESubheader;
    public bool IsSuccess => IsResponse && EndCode == 0;
    public ushort EndCode => IsResponse ? MonitoringTimer : (ushort)0;

    public Slmp3EFrame(
        ushort subheader,
        byte networkNo,
        byte pcNo,
        ushort destModuleIo,
        byte destModuleStation,
        ushort monitoringTimerOrEndCode,
        ushort command,
        ushort subcommand,
        ReadOnlyMemory<byte> data)
        : this(
            subheader,
            networkNo,
            pcNo,
            destModuleIo,
            destModuleStation,
            monitoringTimerOrEndCode,
            command,
            subcommand,
            data,
            serialNo: 0,
            reserved: 0)
    {
    }

    public Slmp3EFrame(
        ushort subheader,
        byte networkNo,
        byte pcNo,
        ushort destModuleIo,
        byte destModuleStation,
        ushort monitoringTimerOrEndCode,
        ushort command,
        ushort subcommand,
        ReadOnlyMemory<byte> data,
        ushort serialNo,
        ushort reserved = 0)
    {
        Subheader = subheader;
        SerialNo = serialNo;
        Reserved = reserved;
        NetworkNo = networkNo;
        PcNo = pcNo;
        DestModuleIo = destModuleIo;
        DestModuleStation = destModuleStation;
        MonitoringTimer = monitoringTimerOrEndCode;
        Command = command;
        Subcommand = subcommand;
        Data = data;
    }

    /// <summary>
    /// 디바이스 일괄 읽기(Batch Read: 0x0401) 요청 프레임 생성
    /// </summary>
    public static Slmp3EFrame CreateReadDeviceRequest(
        MelsecDeviceCode device,
        int headDeviceNo,
        ushort devicePoints,
        bool isBitAccess = false,
        byte networkNo = 0,
        byte pcNo = 0xFF,
        ushort timer = 16,
        MelsecFrameType frameType = MelsecFrameType.Frame3E,
        MelsecSeries series = MelsecSeries.QnA_L,
        ushort serialNo = 0)
    {
        int specLength = SlmpFrameCodecHelper.GetDeviceSpecifierLength(series);
        byte[] data = new byte[specLength];
        SlmpFrameCodecHelper.WriteDeviceSpecifier(data, device, headDeviceNo, devicePoints, series);

        return new Slmp3EFrame(
            subheader: GetRequestSubheader(frameType),
            networkNo: networkNo,
            pcNo: pcNo,
            destModuleIo: 0x03FF,
            destModuleStation: 0,
            monitoringTimerOrEndCode: timer,
            command: 0x0401,
            subcommand: SlmpFrameCodecHelper.GetSubcommand(series, isBitAccess),
            data: data,
            serialNo: frameType == MelsecFrameType.Frame4E ? serialNo : (ushort)0,
            reserved: 0);
    }

    /// <summary>
    /// 워드 디바이스 일괄 쓰기(Batch Write: 0x1401) 요청 프레임 생성
    /// </summary>
    public static Slmp3EFrame CreateWriteWordsRequest(
        MelsecDeviceCode device,
        int headDeviceNo,
        ReadOnlySpan<ushort> values,
        byte networkNo = 0,
        byte pcNo = 0xFF,
        ushort timer = 16,
        MelsecFrameType frameType = MelsecFrameType.Frame3E,
        MelsecSeries series = MelsecSeries.QnA_L,
        ushort serialNo = 0)
    {
        ushort points = (ushort)values.Length;
        int specLength = SlmpFrameCodecHelper.GetDeviceSpecifierLength(series);
        byte[] data = new byte[specLength + (points * 2)];
        SlmpFrameCodecHelper.WriteDeviceSpecifier(data, device, headDeviceNo, points, series);

        for (int i = 0; i < points; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(specLength + (i * 2), 2), values[i]);
        }

        return new Slmp3EFrame(
            subheader: GetRequestSubheader(frameType),
            networkNo: networkNo,
            pcNo: pcNo,
            destModuleIo: 0x03FF,
            destModuleStation: 0,
            monitoringTimerOrEndCode: timer,
            command: 0x1401,
            subcommand: SlmpFrameCodecHelper.GetSubcommand(series, isBitAccess: false),
            data: data,
            serialNo: frameType == MelsecFrameType.Frame4E ? serialNo : (ushort)0,
            reserved: 0);
    }

    /// <summary>
    /// 비트 디바이스 일괄 쓰기(Batch Write: 0x1401, 4-bit nibble packing) 요청 프레임 생성
    /// </summary>
    public static Slmp3EFrame CreateWriteBitsRequest(
        MelsecDeviceCode device,
        int headDeviceNo,
        ReadOnlySpan<bool> values,
        byte networkNo = 0,
        byte pcNo = 0xFF,
        ushort timer = 16,
        MelsecFrameType frameType = MelsecFrameType.Frame3E,
        MelsecSeries series = MelsecSeries.QnA_L,
        ushort serialNo = 0)
    {
        ushort points = (ushort)values.Length;
        int specLength = SlmpFrameCodecHelper.GetDeviceSpecifierLength(series);
        int packedBytes = (points + 1) / 2;
        byte[] data = new byte[specLength + packedBytes];
        SlmpFrameCodecHelper.WriteDeviceSpecifier(data, device, headDeviceNo, points, series);
        SlmpFrameCodecHelper.PackBits(values, data.AsSpan(specLength));

        return new Slmp3EFrame(
            subheader: GetRequestSubheader(frameType),
            networkNo: networkNo,
            pcNo: pcNo,
            destModuleIo: 0x03FF,
            destModuleStation: 0,
            monitoringTimerOrEndCode: timer,
            command: 0x1401,
            subcommand: SlmpFrameCodecHelper.GetSubcommand(series, isBitAccess: true),
            data: data,
            serialNo: frameType == MelsecFrameType.Frame4E ? serialNo : (ushort)0,
            reserved: 0);
    }

    /// <summary>
    /// 3E/4E 응답 프레임 생성 (Subheader 0x00D0/0x00D4, EndCode + 데이터).
    /// </summary>
    public static Slmp3EFrame CreateResponse(
        ushort endCode,
        ReadOnlyMemory<byte> data,
        byte networkNo = 0,
        byte pcNo = 0xFF,
        ushort destModuleIo = 0x03FF,
        byte destModuleStation = 0,
        MelsecFrameType frameType = MelsecFrameType.Frame3E,
        ushort serialNo = 0)
    {
        return new Slmp3EFrame(
            subheader: GetResponseSubheader(frameType),
            networkNo: networkNo,
            pcNo: pcNo,
            destModuleIo: destModuleIo,
            destModuleStation: destModuleStation,
            monitoringTimerOrEndCode: endCode,
            command: 0,
            subcommand: 0,
            data: data,
            serialNo: frameType == MelsecFrameType.Frame4E ? serialNo : (ushort)0,
            reserved: 0);
    }

    private static ushort GetRequestSubheader(MelsecFrameType frameType) =>
        frameType == MelsecFrameType.Frame4E
            ? SlmpFrameCodecHelper.Request4ESubheader
            : SlmpFrameCodecHelper.Request3ESubheader;

    private static ushort GetResponseSubheader(MelsecFrameType frameType) =>
        frameType == MelsecFrameType.Frame4E
            ? SlmpFrameCodecHelper.Response4ESubheader
            : SlmpFrameCodecHelper.Response3ESubheader;
}
