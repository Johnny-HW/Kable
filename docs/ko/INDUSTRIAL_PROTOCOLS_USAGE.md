# 산업·반도체 프로토콜 확장 사용 가이드 (`S7`, `XGT`, `HSMS`, `EtherNet/IP`)

`Kable.S7`, `Kable.Xgt`, `Kable.Hsms`, `Kable.EtherNetIp` 패키지는 `.NET 8`과 `.NET 10`에서 `KableSession`의 비동기 파이프라인, 데드라인, Fail-Fast 단선 감지 및 관측성 계약을 그대로 공유합니다.

---

## 1. Siemens S7comm (`Kable.S7`)

RFC1006(ISO-on-TCP, 기본 포트 `102`) 기반의 S7-300 / S7-400 / S7-1200 / S7-1500 통신 클라이언트입니다. 연결 시 COTP `CR/CC`와 S7 `SetupCommunication` 핸드셰이크를 자동 수행하며, 협상된 `NegotiatedPduSize`에 맞춰 대용량 바이트 읽기/쓰기를 자동 분할(chunking)합니다.

```bash
dotnet add package Kable.S7 --version 1.12.0
```

```csharp
using Kable.S7;

var options = new S7Options
{
    Host = "192.168.0.10",
    Port = 102,
    Rack = 0,
    Slot = 1, // S7-1200/1500은 보통 Rack=0, Slot=1 (S7-300은 Slot=2)
    Timeout = TimeSpan.FromSeconds(3)
};

await using var plc = new S7Client(options);
await plc.ConnectAsync();

await plc.WriteInt16Async("DB1.DBW0", 1234);
short word = await plc.ReadInt16Async("DB1.DBW0");
float temp = await plc.ReadSingleAsync("DB1.DBD4");
bool flag = await plc.ReadBitAsync("M0.1");
await plc.WriteBitAsync("DB1.DBX0.3", true);
```

- **지원 주소 형식**: `DB{n}.DBB{offset}`, `DB{n}.DBW{offset}`, `DB{n}.DBD{offset}`, `DB{n}.DBX{byte}.{bit}`, `MB{n}`/`MW{n}`/`MD{n}`/`M{byte}.{bit}`, `IB{n}`/`I{byte}.{bit}`, `QB{n}`/`Q{byte}.{bit}`.
- **DI 등록**: `services.AddKableS7(o => { o.Host = "192.168.0.10"; o.Slot = 1; });` → `IS7Client` 주입.

---

## 2. LS ELECTRIC XGT FEnet (`Kable.Xgt`)

XGT FEnet Ethernet TCP(기본 포트 `2004`) 클라이언트입니다. 20바이트 FEnet 헤더의 BCC 체크섬 검증과 2바이트 `InvokeId` 기반 동시 다중 요청(CID 다중화)을 지원합니다.

```bash
dotnet add package Kable.Xgt --version 1.12.0
```

```csharp
using Kable.Xgt;
using Kable.Xgt.Protocol;

var options = new XgtOptions
{
    Host = "192.168.0.20",
    Port = 2004,
    CpuInfo = XgtCpuInfo.Xgk, // Xgk, Xgi, Xgr
    Timeout = TimeSpan.FromSeconds(3)
};

await using var xgt = new XgtClient(options);
await xgt.ConnectAsync();

await xgt.WriteWordsAsync("%MW100", new ushort[] { 10, 20, 30 });
ushort[] words = await xgt.ReadWordsAsync("%MW100", 3);

await xgt.WriteBitAsync("%MX0", true);
bool bit = await xgt.ReadBitAsync("%MX0");
```

- **지원 주소 예시**: `%MW100`, `%MB0`, `%MD10`, `%MX0`, `%DW200`, `%DB200` 등 XGT FEnet 변수 표기.
- **DI 등록**: `services.AddKableXgt(o => { o.Host = "192.168.0.20"; o.CpuInfo = XgtCpuInfo.Xgi; });` → `IXgtClient` 주입.

---

## 3. SEMI E37 HSMS-SS & E5 SECS-II (`Kable.Hsms`)

반도체·디스플레이 설비 표준인 HSMS-SS(TCP) 및 SECS-II 바이너리 인코딩/디코딩 클라이언트입니다.

- `ConnectAsync()`에서 `Select.req`/`Select.rsp` 핸드셰이크를 수행합니다.
- 요청-응답은 4바이트 `SystemBytes` CID로 동시 다중화되며, 설비가 보내는 자발적 Primary 메시지(`S5F1` 알람, `S6F11` 이벤트 등 홀수 Function)와 `Linktest.req`는 응답 대기 슬롯을 오염시키지 않고 스트림 경로로 분리 전달됩니다(`AutoReplyLinktest = true` 기본 자동 응답).

```bash
dotnet add package Kable.Hsms --version 1.12.0
```

```csharp
using Kable.Hsms;
using Kable.Hsms.Secs2;

var options = new HsmsOptions
{
    Host = "192.168.0.30",
    Port = 5000,
    SessionId = 1,
    T3ReplyTimeout = TimeSpan.FromSeconds(45),
    T6ControlTimeout = TimeSpan.FromSeconds(5),
    AutoSelect = true,
    AutoReplyLinktest = true
};

await using var hsms = new HsmsClient(options);
hsms.PrimaryMessageReceived += async (_, primary) =>
{
    Console.WriteLine($"Event S{primary.Header.Stream}F{primary.Header.Function}");
    if (primary.Header.ReplyExpected)
        await hsms.ReplyAsync(primary, SecsItem.B(0x00));
};

await hsms.ConnectAsync();

// S1F13 Establish Communications 요청
var reply = await hsms.SendPrimaryAsync(
    stream: 1,
    function: 13,
    body: SecsItem.L(SecsItem.A("HOST"), SecsItem.A("1.0")));
```

- **SECS-II 아이템 팩토리**: `SecsItem.L(...)`, `SecsItem.A(...)`, `SecsItem.B(...)`, `SecsItem.Bool(...)`, `SecsItem.I1/I2/I4/I8(...)`, `SecsItem.U1/U2/U4/U8(...)`, `SecsItem.F4/F8(...)`.
- **DI 등록**: `services.AddKableHsms(o => { o.Host = "192.168.0.30"; o.Port = 5000; o.SessionId = 1; });` → `IHsmsClient` 주입.

---

## 4. ODVA EtherNet/IP Explicit Messaging (`Kable.EtherNetIp`)

벤더 중립 ODVA EtherNet/IP Explicit Messaging(TCP 포트 `44818`) 클라이언트입니다. 8바이트 `SenderContext` 기반 CID 다중화로 동시 CIP 요청을 처리합니다.

```bash
dotnet add package Kable.EtherNetIp --version 1.12.0
```

```csharp
using Kable.EtherNetIp;

var options = new EtherNetIpOptions
{
    Host = "192.168.0.40",
    Port = 44818,
    Timeout = TimeSpan.FromSeconds(3),
    AutoRegisterSession = true
};

await using var eip = new EtherNetIpClient(options);
await eip.ConnectAsync();

var identity = await eip.ListIdentityAsync();
byte[] data = await eip.GetAttributeSingleAsync(classId: 0x04, instanceId: 100, attributeId: 3);
await eip.SetAttributeSingleAsync(classId: 0x04, instanceId: 101, attributeId: 3, new byte[] { 1, 2, 3, 4 });
```

- **DI 등록**: `services.AddKableEtherNetIp(o => { o.Host = "192.168.0.40"; });` → `IEtherNetIpClient` 주입.

---

## 공통 운영 규칙

- 모든 클라이언트는 비동기 `IAsyncDisposable`을 구현하므로 `await using` 또는 `await client.DisposeAsync()`로 정리합니다.
- 연결 단선 시 `DeviceDisconnectedException`, 응답 지연 시 `DeviceTimeoutException`이 호출 지점에서 발생합니다.
- [설치·지원 환경 안내](RELEASE_GUIDE.md) 및 [세션 수명 계약](CONNECTION_LIFECYCLE.md)을 함께 참고하세요.
