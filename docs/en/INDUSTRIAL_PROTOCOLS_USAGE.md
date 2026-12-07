# Industrial & Semiconductor Protocol Guides (`S7`, `XGT`, `HSMS`, `EtherNet/IP`)

`Kable.S7`, `Kable.Xgt`, `Kable.Hsms`, and `Kable.EtherNetIp` target `.NET 8` and `.NET 10` and share `KableSession`'s asynchronous pipeline, request deadlines, Fail-Fast disconnect propagation, and observability contracts.

---

## 1. Siemens S7comm (`Kable.S7`)

RFC1006 (ISO-on-TCP, default port `102`) client for S7-300 / S7-400 / S7-1200 / S7-1500 controllers. Performs COTP `CR/CC` and S7 `SetupCommunication` handshakes on `ConnectAsync()` and automatically chunks large reads/writes to the negotiated `NegotiatedPduSize`.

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
    Slot = 1, // Typically Rack=0, Slot=1 for S7-1200/1500 (Slot=2 for S7-300)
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

- **Supported address formats**: `DB{n}.DBB{offset}`, `DB{n}.DBW{offset}`, `DB{n}.DBD{offset}`, `DB{n}.DBX{byte}.{bit}`, `MB{n}`/`MW{n}`/`MD{n}`/`M{byte}.{bit}`, `IB{n}`/`I{byte}.{bit}`, `QB{n}`/`Q{byte}.{bit}`.
- **DI registration**: `services.AddKableS7(o => { o.Host = "192.168.0.10"; o.Slot = 1; });` registers `IS7Client`.

---

## 2. LS ELECTRIC XGT FEnet (`Kable.Xgt`)

LS ELECTRIC XGT FEnet Ethernet TCP client (default port `2004`) with 20-byte header BCC checksum verification and concurrent `InvokeId` correlation multiplexing.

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

- **Supported variable strings**: `%MW100`, `%MB0`, `%MD10`, `%MX0`, `%DW200`, `%DB200`, etc.
- **DI registration**: `services.AddKableXgt(o => { o.Host = "192.168.0.20"; o.CpuInfo = XgtCpuInfo.Xgi; });` registers `IXgtClient`.

---

## 3. SEMI E37 HSMS-SS & E5 SECS-II (`Kable.Hsms`)

Semiconductor equipment communication client implementing SEMI E37 HSMS-SS framing and SEMI E5 SECS-II binary encoding/decoding.

- `ConnectAsync()` performs the `Select.req`/`Select.rsp` handshake.
- Requests correlate concurrently by 4-byte `SystemBytes` CID, while unsolicited inbound primary messages (odd Function such as `S5F1` alarms or `S6F11` events) and `Linktest.req` are routed on the inbound stream without interfering with pending replies (`AutoReplyLinktest = true` responds automatically).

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

// S1F13 Establish Communications
var reply = await hsms.SendPrimaryAsync(
    stream: 1,
    function: 13,
    body: SecsItem.L(SecsItem.A("HOST"), SecsItem.A("1.0")));
```

- **SECS-II factories**: `SecsItem.L(...)`, `SecsItem.A(...)`, `SecsItem.B(...)`, `SecsItem.Bool(...)`, `SecsItem.I1/I2/I4/I8(...)`, `SecsItem.U1/U2/U4/U8(...)`, `SecsItem.F4/F8(...)`.
- **DI registration**: `services.AddKableHsms(o => { o.Host = "192.168.0.30"; o.Port = 5000; o.SessionId = 1; });` registers `IHsmsClient`.

---

## 4. ODVA EtherNet/IP Explicit Messaging (`Kable.EtherNetIp`)

Vendor-agnostic ODVA EtherNet/IP Explicit Messaging client (TCP port `44818`) using 8-byte `SenderContext` correlation multiplexing.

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

- **DI registration**: `services.AddKableEtherNetIp(o => { o.Host = "192.168.0.40"; });` registers `IEtherNetIpClient`.

---

## Shared Operational Contracts

- All clients implement `IAsyncDisposable`; dispose with `await using` or `await client.DisposeAsync()`.
- Disconnects raise `DeviceDisconnectedException` and request deadlines raise `DeviceTimeoutException` at the caller `await`.
- See [Installation and supported environments](RELEASE_GUIDE.md) and [Session lifetime](CONNECTION_LIFECYCLE.md) for lifecycle details.
