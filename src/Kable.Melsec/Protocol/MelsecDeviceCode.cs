namespace Kable.Melsec.Protocol;

/// <summary>
/// 미쓰비시 MC 프로토콜 디바이스 코드 (SLMP 3E/4E 바이너리 기준)
/// </summary>
public enum MelsecDeviceCode : byte
{
    // 워드/비트 공용 또는 워드 전용
    D = 0xA8,   // 데이터 레지스터 (Data Register) - Word (Decimal)
    W = 0xB4,   // 링크 레지스터 (Link Register) - Word (Hex)
    R = 0xAF,   // 파일 레지스터 (File Register) - Word (Decimal)
    ZR = 0xB0,  // 확장 파일 레지스터 (File Register Consecutive) - Word (Decimal)
    SD = 0xA9,  // 특수 레지스터 (Special Register) - Word (Decimal)
    SW = 0xB5,  // 링크 특수 레지스터 (Link Special Register) - Word (Hex)
    TN = 0xC2,  // 타이머 현재값 (Timer Current Value) - Word (Decimal)
    CN = 0xC5,  // 카운터 현재값 (Counter Current Value) - Word (Decimal)
    Z = 0xCC,   // 인덱스 레지스터 (Index Register) - Word (Decimal)

    // 비트 전용 / 비트·워드 공용
    M = 0x90,   // 내부 릴레이 (Internal Relay) - Bit/Word (Decimal)
    SM = 0x91,  // 특수 릴레이 (Special Relay) - Bit/Word (Decimal)
    X = 0x9C,   // 입력 릴레이 (Input Relay) - Bit/Word (Hex)
    Y = 0x9D,   // 출력 릴레이 (Output Relay) - Bit/Word (Hex)
    L = 0x92,   // 래치 릴레이 (Latch Relay) - Bit/Word (Decimal)
    F = 0x93,   // 공보 릴레이 (Annunciator) - Bit/Word (Decimal)
    B = 0xA0,   // 링크 릴레이 (Link Relay) - Bit/Word (Hex)
    SB = 0xA1,  // 링크 특수 릴레이 (Link Special Relay) - Bit/Word (Hex)
    TC = 0xC0,  // 타이머 코일 (Timer Coil) - Bit (Decimal)
    TS = 0xC1,  // 타이머 접점 (Timer Contact) - Bit (Decimal)
    CC = 0xC3,  // 카운터 코일 (Counter Coil) - Bit (Decimal)
    CS = 0xC4   // 카운터 접점 (Counter Contact) - Bit (Decimal)
}
