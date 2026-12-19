# 📋 Changelog

All notable changes to the **Kable** project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [3.2.1] - 2026-12-19

### Fixed
- **Deterministic serial error abort ordering (`Kable.Transport.SerialPortStream`)**: Aborted `_lifetime` before invoking `OnSerialError` in `SerialPortStreamConnectionContext.HandleSerialError` so `ConnectionClosed.IsCancellationRequested` is already `true` when error callbacks run, and synchronized `NativeErrorReceivedEvent_PropagatesAndUnsubscribesOnDispose` on `ConnectionClosed`.

---

## [3.2.0] - 2026-12-19

### Added
- **Idle T8 partial-frame abort (`Kable.Hsms`)**: Added `HsmsT8ConnectionListener` / `HsmsT8PipeReader` so `HsmsServer` aborts stalled partial HSMS frames when `T8NetworkIntercharacterTimeout` elapses while waiting for additional bytes, raising `IntercharacterTimeoutT8`.
- **Single-selected-session gate (`Kable.Hsms`)**: Added `HsmsOptions.SingleSelectedSession` (default `false`); when `true`, a second client's `Select.req` receives `Select.rsp` status `1` (Already Active) and its `Separate.req` cannot tear down the active primary session (`HsmsServerSessionCoordinator`).
- **Active server `Linktest.req` watchdog & live timer updates (`Kable.Hsms`)**: Added `HsmsServerLinktestWatchdog` to send periodic `Linktest.req` (`SessionId=0xFFFF`) with `T6ControlTimeout` abort on missing `Linktest.rsp`, plus `HsmsServer.UpdateTimers(t3ReplyTimeout, linktestInterval)` for runtime timer reconfiguration.
- **Raw-frame spool replay helpers (`Kable.Hsms`)**: Added `HsmsCodec.EncodeFrame`, `HsmsCodec.DecodeFrame`, `HsmsCodec.WithSystemBytes`, `HsmsServer.SendRawFrameAsync`, and `HsmsServer.SendAndAwaitReplyAsync`.

---

## [3.1.0] - 2026-12-15

### Added
- **SEMI E30 GEM (`Kable.Gem`)**: Added `GemEngine`, `IGemEngine`, `GemStreamRouter`, `GemVariableRegistry`, `GemEventManager`, `GemAlarmManager`, `GemRecipeManager`, SQLite WAL spooling, FDC trace, declarative YAML model loading, and 200mm legacy dialect support.
- **SEMI GEM300 (`Kable.Gem300`)**: Added `Gem300Engine` and `Gem300HostSimulator` covering E39, E40, E84, E87, E90, E94, E116, E142, and E157.
- **SEMI Interface A EDA (`Kable.Eda`)**: Added E125, E132, and E134 library and tests.
- **SECS-I / HSMS-GS / `HsmsServer` (`Kable.Hsms`)**: Added passive HSMS server hosting plus SEMI E4 SECS-I and SEMI E37.2 HSMS-GS transports.
- **Transports, UI & Source Generators**: Added `Kable.Transport.SerialPortStream`, `Kable.UI.Avalonia`, and `[BinaryPacket]`, `[GemHandler]`, and `[S7DataBlock]` incremental source generators.
- **xUnit v3 / MTP suite & soak runner**: Migrated test projects to xUnit v3 / Microsoft.Testing.Platform and added real-socket SQLite WAL soak tests.

---

## [3.0.2] - 2026-12-09

### Fixed
- **Deterministic FIFO queue teardown (`FifoGate`)**: Replaced `ResponseRouter<TMessage>`'s internal `SemaphoreSlim` with `FifoGate` so `FailAll(Exception)` and `Dispose()` deterministically fault all queued FIFO waiters without relying on `_lifecycle.SessionToken` cancellation links or `.NET 10` `SemaphoreSlim.WaitAsync` dispose/cancellation races.

---

## [3.0.1] - 2026-12-09

### Fixed
- **FIFO semaphore disposal race**: Guarded `ResponseRouter<TMessage>` FIFO `SemaphoreSlim` acquisition/release and `KableSession` FIFO request unwinding against `ObjectDisposedException` when concurrent `DisposeAsync()` completes before queued/active request continuations finish `EndFifo()`.

---

## [3.0.0] - 2026-12-09

### Breaking Changes
- **IAsyncDisposable-only profile clients**: Removed synchronous `IDisposable` from `IKableProfileClient<TPeriodic, TAperiodic>`, `IKableProfileClient`, and `KableProfileClientBase<TPeriodic>`.
- **Unified IPC NamedPipe transport**: Consolidated legacy `NamedPipeConnection` and `IpcNamedPipe` types into `Kable.Transport.Ipc` (`IpcNamedPipeConnectionContext`, `IpcNamedPipeClientFactory`, `IpcNamedPipeServerListener`) backed by `StreamConnectionLifetime`.
- **Extracted `Kable.Security` package**: Moved `PathAndHashLaunchGuard`, `SingleFlightConcurrencyGuard`, and `TokenAuthValidator` (`Kable.Security.Guards`) out of `Kable.Core` into the standalone `Kable.Security` NuGet package.
- **Consolidated Modbus RTU into `Kable.Modbus`**: Moved `ModbusRtuCodec`, `IKableModbusChannel`, and `KableModbusDeviceChannel` from `Kable`/`Kable.Core` into `Kable.Modbus`.
- **Unified protocol client contracts**: Added `IsConnected`, `ConnectAsync`, and `DisconnectAsync` to `IMelsecPlcClient` and `IModbusMaster`, along with typed `MelsecException` and `ModbusException` inheriting from `KableException`.
- **Package & dependency boundaries**: Marked `Kable.Engine.Disruptor` as non-packable (`<IsPackable>false</IsPackable>`) and removed excessive `Kable` project references from `Kable.SharedMemory`, `Kable.Mqtt`, `Kable.OpcUa`, and `Kable.Host`.

### Added
- **`INumericCorrelationCodec<TMessage>`**: Added zero-allocation `ulong` correlation ID routing fast-path in `Kable.Core`, `ResponseRouter<TMessage>`, and `KableSession<TMessage>`, implemented by `ModbusTcpCodec`, `EtherNetIpCodec`, `HsmsCodec`, and `XgtCodec`.
- **`IKableError` contract**: Added `IKableError` (`ErrorCode`, `GetLocalizedMessage()`) in `Kable.Core` and implemented it across `KableException` and `DeviceTimeoutException`.
- **Shared lifecycle & stream helpers**: Extracted `ManagedSessionLifecycle<TMessage>` for industrial protocol clients, `StreamConnectionLifetime` for stream transports, and `SessionLifecycleCoordinator`, `SessionTeardownHelper`, `AlarmInboundChannel<TMessage>`, `SessionStreamMultiplexer<TMessage>`, and `StreamChannelWaiter<TMessage>` in `KableSession`.
- **Kable.Melsec .NET 8 support**: Multi-targeted `Kable.Melsec` to `net8.0;net10.0` and validated package consumption on both runtimes.

### Changed
- Replaced `VerifyConcurrentStart.ps1` with cross-platform `tools/release/verify_concurrent_start.py` across CI/publish workflows and `VerifySolution.ps1`.
- Aligned test project symmetry by relocating `Kable.Modbus`-dependent tests from `Kable.Tests` to `Kable.Modbus.Tests` and adding `Kable.Security.Tests`.

### Fixed
- Restored synchronous session `CancellationTokenSource` cancellation in `KableSession.Cleanup` to prevent thread-pool starvation deadlocks during teardown.

---

## [2.0.0] - 2026-12-09

### Breaking Changes
- Enforced `IAsyncDisposable`-only lifecycle across `IDeviceSession<TMessage>`, `IKableSimpleClient`, `KableSession<TMessage>`, and `ModbusRtuRequestSession` by removing synchronous `Dispose()`.
- Removed `[Obsolete]` synchronous `Open()` and `Close()` methods from `IKableModbusChannel` and `KableModbusDeviceChannel` (use `OpenAsync` / `CloseAsync`), eliminating all `VSTHRD002` sync-over-async paths.

### Fixed
- Serialized `DisposeAsync()` via `_lifecycleGate` across `Kable.S7`, `Kable.Xgt`, `Kable.Hsms`, and `Kable.EtherNetIp` clients to prevent concurrent connect/dispose `ObjectDisposedException` races.
- Tracked and disposed owned `X509Certificate2` and `AnonymousIdentityToken` instances in `OpcUaClientBridge` (`DisposeIdentity()`).
- Forwarded `CancellationToken` in `GrpcConnectionContext.PumpOutboundClientAsync` (`CA2016`), closed listener before draining sessions in `DaemonService` (`IDISP013`), and migrated `Stream.DisposeAsync`, `PipeReader`/`PipeWriter.CompleteAsync`, and `CancellationTokenSource.CancelAsync` under `#if !NETSTANDARD2_0` (`CA1849`).
- Resolved `CA2007`, `CA2208`, `CA1508`, `CA1823`, `CA1305`, `CA1307`, `CA1870`, `CA2250`, WPF ViewModel `sealed`/`IDisposable` (`CA1063`/`CA1816`), and test empty-catch violations.

### Changed
- Converted direct `ILogger` calls across `Kable.EtherNetIp`, `Kable.S7`, `Kable.Hsms`, `Kable.Xgt`, and `Kable.Mqtt` to zero-GC `[LoggerMessage]` helpers (`CA1848`/`CA1873`).
- Extracted internal `RequestSlotBase<TMessage>` and `CipCpfReader` to eliminate structural duplication between `CidRequestSlot`/`FifoRequestSlot` and `CipIdentityParser`/`CipProtocol`.
- Tokenized hardcoded colors (`po:Freeze="True"`) and promoted shared card/typography/grid styles across `Kable.UI.Wpf` and `Kable.ConfigStudio`.
- Added root `.editorconfig`, `FastBuild` toggle, SARIF v2.1 `ErrorLog` output, and Roslyn analyzers (`IDisposableAnalyzers`, `Microsoft.VisualStudio.Threading.Analyzers`, `Meziantou.Analyzer`).

---

## [1.12.0] - 2026-12-07

[Release notes](docs/releases/1.12.0.md) / [한국어](docs/releases/1.12.0.ko.md).

### Added
- **`Kable.S7`**: Siemens S7comm (RFC1006 ISO-on-TCP, port 102) client, codec, COTP/S7 handshake, automatic PDU chunking, symbolic address parser, and DI extensions (`AddKableS7`).
- **`Kable.Xgt`**: LS ELECTRIC XGT FEnet Ethernet TCP (port 2004) client, codec, BCC checksum validation, concurrent `InvokeId` CID multiplexing, and DI extensions (`AddKableXgt`).
- **`Kable.Hsms`**: SEMI E37 HSMS-SS and SEMI E5 SECS-II client, codec, `SystemBytes` CID multiplexing, unsolicited inbound primary message separation, SECS-II item encoder/decoder, and DI extensions (`AddKableHsms`).
- **`Kable.EtherNetIp`**: Vendor-agnostic ODVA EtherNet/IP Explicit Messaging (TCP 44818) client, CIP codec, `SenderContext` multiplexing, and DI extensions (`AddKableEtherNetIp`).
- Restored `test-linux` (`ubuntu-latest`) CI validation across all 16 cross-platform test projects in `.github/workflows/ci.yml`.
- Korean and English usage guides for the new industrial and semiconductor protocols (`docs/*/INDUSTRIAL_PROTOCOLS_USAGE.md`).

### Changed
- Replaced dual `Channel` + `Task.WhenAny` outbound loops with a single-reader two-lane `OutboundQueue<T>` and pooled `OutboundCommand<T>` (`IValueTaskSource<bool>`).
- Added 1-hop fire-and-forget send bypass (`RentFireAndForget` + `IOutboundFailureSink`) when no `ICommObserver` is attached, and eliminated `RequestFifoAsync` cancellation delegate closures (`IOutboundCancellationSource`).
- Replaced per-request `CancellationTokenSource` / `TaskCompletionSource` pairs with reusable generation-safe `FifoRequestSlot<T>`, pooled `CidRequestSlot<T>` / `CidSlotPool<T>` (cap 64), reusable `ITimer` instances, and `PoolingAsyncValueTaskMethodBuilder<>` on `.NET 6+`.

### Fixed
- Removed synchronous `Abort()` calls from `FifoRequestSlot` timer/cancellation callbacks and switched `.NET 5+` cleanup to non-blocking `reg.Unregister()`, restoring sub-millisecond in-flight cancellation latency.
- Passed a cached abort exception to `Output.CompleteAsync(...)` in `StreamConnectionLifetime.DisposeCoreAsync()` after transport abort, preventing closed-pipe flush `ObjectDisposedException` races.
- Normalized `\` and `/` separators and rejected Windows drive-letter prefixes in `ProtocolPackPersistence.Save` for consistent POSIX/Linux path-traversal protection, and aligned mTLS EOF assertion with Linux OpenSSL TLS 1.2 behavior.

---

## [1.11.0] - 2026-11-23

[Release notes](docs/releases/1.11.0.md) / [한국어](docs/releases/1.11.0.ko.md).

### Added
- Release XML documentation (`lib/*/*.xml`), `.snupkg` symbol packages, portable PDBs, and built-in .NET SDK SourceLink across all library packages.
- Central Package Management (`Directory.Packages.props`) with TFM-aligned `Microsoft.Extensions.*` (`8.0.0` on `netstandard2.0`/`net8.0`, `10.0.8` on `net10.0`) and GA `System.IO.Ports`.
- Binary-compatible `IpcNamedPipe` constructor overloads accepting `bool currentUserOnly` for explicit cross-account opt-in.
- Optional MQTT `Username`, `Password`, `UseTls`, and `AllowUntrustedCertificates` settings on `MqttOptions`.
- `LaunchCommand.RedirectStandardStreams` (default `false`) and `VirtualDeviceSimulator.StopAsync()` / `IAsyncDisposable`.
- Shared `PacketLogGrid` control, frozen `IosTheme.Colors.xaml` brushes (`po:Freeze="True"`), and the `Kable.UI.Wpf.Tests` test project.

### Changed
- **Fail-Closed `PathAndHashLaunchGuard`**: Rejects execution when the allowlist is empty, checks full paths before filenames, and enforces SHA-256 verification whenever hashes are configured.
- **`IpcNamedPipe`**: Defaults to `PipeOptions.CurrentUserOnly` on .NET 8/10.
- **`Kable.Mqtt`**: Throws `DeviceDisconnectedException` on disconnected QoS 1/2 publishes while logging and dropping QoS 0; rejects non-finite metric values and wildcard topic segments.
- **`GuardedProcessLauncher`**: Blocks dangerous environment variable overrides, validates/normalizes `WorkingDirectory`, and avoids capturing redirected streams unless opted in.
- Marked legacy `OpcUaClientBridge(string, ...)` and four unimplemented generator attributes `[Obsolete]` while keeping compatibility.

### Fixed
- Guarded `SharedMemoryRingBuffer` and `SharedMemoryWaveformBuffer` against corrupted `Head`/`Tail` OOB access, wait/dispose races, stale `AutoReset` wakeups, and duplicate kernel events.
- Fixed Roslyn incremental caching (`CommandModel`), per-command output, `KABLEGEN001` non-partial diagnostics, root-pack file binding, control/keyword escaping, and duplicate constant/enum suffixes in `Kable.Generators`.
- Fixed session shutdown alarm spool loss, `StartAsync` timeout connection leaks, canceled stream hot-spin, `TimeProvider` timestamp mismatches, `KableLocalizer` thread safety, `SingleFlightConcurrencyGuard` lock eviction races, transport cleanup leaks, and MELSEC/Modbus outbound frame length validation.
- Fixed gRPC server stream/CTS leaks, client connect token lifetime, 5-RPC auth header cloning, and OPC UA reconnect `KeepAlive`/session cleanup.
- Prevented `ProtocolPackPersistence.Save` path traversal, added schema/range/typeKind validation, and switched `ProtocolPackYaml` to static cached single-pass parsing.
- Fixed WPF duplicate telemetry logging, missing units, unwired `FilterText` views, per-packet UI flooding (50 ms batched flush), UI-thread blocking in `VirtualDeviceSimulator`/`ConfigStudio`, and flaky test port/delay/parallel-arena races.

---

## [1.10.1] - 2026-10-29

[Release notes](docs/releases/1.10.1.md) / [한국어](docs/releases/1.10.1.ko.md).

### Fixed
- Preserve FIFO safe-close and timeout exceptions when tracing or message formatting fails.
- Keep heartbeat monitoring active during stalled Ping writes and close on Ping creation failure.
- Validate binary outbound payload limits before writing length headers.

### Changed
- Apply the configured TimeProvider to request deadlines on .NET 8/10.
- Make timeout regression tests use controlled virtual time.

---

## [1.10.0] - 2026-10-28

[Release notes](docs/releases/1.10.0.md) / [한국어](docs/releases/1.10.0.ko.md).

### Added
- Multi-client server contracts, builder and host with independent per-connection codecs and lifecycle/message events.
- Targeted sends, bounded broadcast queues, connection limits, deadlines and graceful outgoing drain with abort fallback.
- Optional PacketTraceRecord.ConnectionId with the original constructor preserved.
- English/Korean server guides and packaged server verification on .NET 8/10.

---

## [1.9.2] - 2026-10-28

[Release notes](docs/releases/1.9.2.md) / [한국어](docs/releases/1.9.2.ko.md).

### Added
- YAML Protocol Pack loading, validation, persistence and AdditionalFiles source generation.
- AsciiLine command/reply types, endpoint option factories and Modbus/MELSEC map constants.
- Shared-memory UI session reconnection without restarting devices.
- Modbus TCP Coil operations, a serialized Serial RTU master, named device registration and scaled PLC tags.
- TCP TLS/mTLS and bounded MQTT/OPC UA subscriptions with connection/subscription recovery.
- OPC UA security policy selection, certificate trust stores, and username/certificate identities.
- Release documentation, package README/license inclusion, and isolated .NET 8/10 console/WPF package verification.

### Changed
- Use explicit alarm classification and a bounded telemetry delivery worker; saturated Wait backlogs now terminate with TelemetryBufferOverflowException.
- Separate response reservations, telemetry delivery and alarm spool ownership behind the existing session API.
- Support request/response framing in Modbus RTU and MELSEC SLMP 3E codecs.
- Set the shared package version to 1.9.2; publication and public-feed validation completed.
- Support .NET 8 and .NET 10 in Modbus, MQTT and OPC UA modules.
- Use secure defaults for OPC UA Options/DI; retain the legacy string constructor for unsecured compatibility.

### Fixed
- Route normal NO_FAULT-style replies correctly and retry decoding complete frames after consumed garbage.
- Complete TCP/NamedPipe cleanup after Abort, serialize concurrent abort/disposal and share disposal completion.
- Release MQTT/OPC UA subscription resources even when recovery workers fault.
- Honor Serial connection cancellation and dispose connections that open after cancellation.
- Complete Serial cleanup after Abort and validate Modbus response headers, quantities and write acknowledgements.

---

## [1.9.1] - 2026-10-26

[Release notes](docs/releases/1.9.1.md) / [한국어](docs/releases/1.9.1.ko.md).

### Fixed
- Preserve the original connection failure for uncanceled concurrent `StartAsync` callers when session cleanup cancels their linked wait token. Caller cancellation and shutdown interruption remain unchanged.

### Changed
- Run automatic library CI on Windows only; remove the Linux test job. Framework targets and public APIs are unchanged.
- Require the controlled startup-race regression before publishing.

---

## [1.9.0] - 2026-10-26

See [release notes and upgrade guidance](docs/releases/1.9.0.md) / [한국어](docs/releases/1.9.0.ko.md).

### Added
- `PcapStreamObserverOptions`, configurable recording/view capacities, `Completion`, `LastError`, and per-stream drop counters.
- Isolated NuGet consumer validation for generator packages in Windows CI.

### Changed
- Modbus channel deadlines cover queue waiting; Close/Dispose interrupt active I/O and serialize cleanup.
- PCAP recording uses a bounded queue and one writer; disposal drains accepted records on success.
- PCAP live-view streams drop oldest records at capacity. Recording overflow stops recording and exposes an error.

### Fixed
- Close Modbus connections after transmitted requests time out, are canceled, or fail, preventing late-response reuse.
- Recover noise before short Modbus responses without discarding valid partial read requests; fail stalled noise tests promptly.
- Skip FIFO/CID raw-byte snapshots when no observer is configured.
- Remove generator-only runtime dependency metadata that caused NU5128 without suppressing the warning.

---

## [1.8.2] - 2026-10-16

### Added
- **Modbus Protocol Expansion (`Kable.Modbus`)**:
  - Implemented Read Discrete Inputs (FC02), Read Input Registers (FC04), and Write Single Coil (FC05) in `IModbusMaster`, `ModbusTcpMaster`, and `ModbusTcpMessage`.
- **Wire-Level Observability & Raw Byte Tracing (`Kable.Core`, `Kable`)**:
  - Introduced `IRawByteProvider` interface for protocol messages to expose wire-level byte buffers.
  - Added `CommTrafficContext` and integrated `PacketTraceRecord` event logging within `KableSession` inbound and outbound message pipelines for zero-alloc wire tracing.

### Fixed
- **Modbus Response Validation (`Kable.Modbus`)**:
  - Added strict payload size, byte count, and register count validation on Modbus read responses to prevent processing truncated or malformed frames.
- **Session Concurrency & Cancellation Reliability (`Kable`)**:
  - Validated timeout bounds before reserving correlation IDs in `KableSession` to eliminate orphaned tracking slots under immediate caller cancellation.
  - Preserved correlation ID ownership during request cleanup and cancellation races.
  - Reused outbound queue wait tasks and respected shutdown token cancellation without leaking or hanging waiters.
  - Honored cancellation tokens for concurrent `StartAsync` callers cleanly.

### Refactoring & Testing
- **Session Modularization**:
  - Decomposed `KableSession` into domain-specific partials (`KableSession.Loops.cs`, `KableSession.Messaging.cs`, etc.) adhering to the modular limit.
- **Test Suite Separation**:
  - Reorganized and partitioned reliability tests into domain fixtures (`SessionStreamReliabilityTests`, `SessionStreamResilienceTests`, etc.).
  - Separated localization catalogs by language and verified 100% test pass rate across all 12 test suites (296 tests).

---

## [1.8.0] - 2026-10-12

### Added
- **Multi-Transport Communication Health & Quality Metrics (`Kable.Core`)**:
  - Introduced unified `CommHealthMetrics` snapshot and `DeviceConnectionState` (`Disconnected`, `Connecting`, `Connected`, `Simulated`, `Faulted`).
  - Added zero-allocation lock-free tracker `CommHealthTracker` backed by `Interlocked` primitives and `ZeroAllocLatencyCollector`:
    - Real-time round-trip latency (`LastRttMs`), exponential moving average (`AvgRttMs`, $\alpha=0.2$), and jitter/percentile metrics (`P99RttMs`).
    - Full packet counters (`TotalTxPackets`, `TotalRxPackets`, `ErrorPackets`) and dynamic error percentage (`ErrorRatePercentage`).
  - Exposed `HealthMetrics` property across `IDeviceSession<TMessage>`, `IKableSimpleClient`, and `KableProfileClientBase`.
  - Automatically attached hardware/simulated detection: virtual and mock connection contexts default to `Simulated` state.
- **WPF Health & Metrics Monitoring Strip (`Kable.UI.Wpf`)**:
  - Integrated dynamic status badge strip into `RawPacketLogStreamView`:
    - Visual connection state badge (`Connected` green, `Simulated` orange, `Connecting` blue, `Faulted` red).
    - Real-time RTT display, Tx/Rx counters, and error rate tracking.
- **OpenTelemetry Error & Health Bridge (`Kable.Observability.OpenTelemetry`)**:
  - Added `kable.packets.errors` counter and `RecordHealthMetrics` session bridge to Prometheus/OTel exporters.

## [1.7.0] - 2026-10-02

### Added
- **High-Frequency Latency Profiler & Zero-Alloc Metric Runner (`Kable.Benchmarks`)**:
  - Implemented `ZeroAllocLatencyCollector` backed by pre-allocated circular ring buffer for zero-overhead, 0-GC latency sampling.
  - Added [LatencyProfileRunner.cs](file:///d:/Johnny/00.New/02.SoftwareLib/01.Kable/tests/Kable.Benchmarks/LatencyProfileRunner.cs) evaluating 50,000 round-trip loopback requests:
    - **Mean**: 21.84 μs, **P50**: 20.10 μs, **P95**: 31.90 μs, **P99**: 55.60 μs, **CV**: 1.2386.
- **Deterministic Time Virtualization (`TimeProvider`)**:
  - Integrated `TimeProvider` into `HeartbeatOptions` and `KableSession` with multi-targeting support (`netstandard2.0`, `net8.0`, `net10.0`).
  - Virtualized heartbeat watchdog and timeout test suite (`HeartbeatWatchdogTests`) using `FakeTimeProvider` for zero-wall-clock-flakiness CI verification.

### Fixed
- **SharedMemory TOCTOU Concurrency Safety (`Kable.SharedMemory`)**:
  - Eliminated `AccessViolationException` caused by concurrent pointer access during `Dispose()` via atomic in-flight I/O tracking (`_activeIoCount`) and spin-wait unmapping guardrails.
  - Added concurrent read/write vs. dispose stress test suite (`SharedMemorySafetyTests`).

### Performance
- **MQTT Telemetry Zero-Copy & Allocation Reduction (`Kable.Mqtt`)**:
  - `PublishRawAsync`: Replaced buffer duplication (`.ToArray()`) with zero-copy `ArraySegment<byte>` extraction via `MemoryMarshal.TryGetArray`.
  - `PublishMetricAsync`: Switched JSON serialization to `Utf8JsonWriter` over streaming buffers.

### Refactoring & Samples
- **Sample Directory Layout Standardization**:
  - Reorganized root `DEMO/` application into standard layout at `samples/Kable.ConfigStudio/` with full Release build validation.
- **Zero-GC & Micro-Latency Audit Report Completion**:
  - Finalized [DESIGN/zero_gc_audit_report.md](file:///d:/Johnny/00.New/02.SoftwareLib/01.Kable/DESIGN/zero_gc_audit_report.md) with comprehensive verification across all 12 test projects (320 tests, 100% pass).

## [1.6.0] - 2026-10-01

### Added
- Configured default request timeouts, same-message-type request extension, and `KableSimple.OpenAsync(KableDeviceOptions)`.
- Builder configuration for session queues, alarm handling, and heartbeat.
- Opt-in `ReconnectingKableClient` with finite attempts, fresh connections, preserved subscriptions, and no command replay.
- Compiled advanced usage examples and CI execution of QuickStart.

### Fixed
- Legacy `TimeoutMs` remains effective until `ConnectTimeoutMs` is explicitly supplied.
- Simple clients release resources on initialization failure and validate default timeout options.
- ASCII/UTF-8 encoding writes directly to output buffers on modern .NET; netstandard2.0 uses pooled arrays.

### Documentation
- Clarified event delivery, lifecycle and recovery contracts; restored top-level specification entry points.
- Replaced blanket allocation claims with scoped Release measurements for 16 codec/session cases.

## [1.5.0] - 2026-09-30

### Added
- **Core Engine Concurrency & Reliability Hardening (`KableSession`)**:
  - **Unified Cleanup & Exception Propagation (`KableSession.Lifecycle.cs`)**:
    - Performed cleanup exactly once by the first caller, while all concurrent and subsequent callers await `_cleanupTcs.Task`.
    - Eliminated early return on stopped/disposed state, ensuring calls route through the shared cleanup task without accessing disposed synchronization primitives (`TC_REL_30`).
    - Guaranteed identical failure propagation across concurrent/subsequent callers without swallowing exceptions, and ensured underlying transport connection disposal exactly once.
    - Concurrent `StartAsync` deduplication: Guarantees that simultaneous connection attempts invoke `ConnectAsync` exactly once (`TC_REL_19`).
    - Single cleanup runner safety: Protects against infinite wait or deadlock scenarios during hardware link termination (`TC_REL_18`).
  - **Decoupled Asynchronous Alarm Spool Architecture (`AlarmSpooler`)**:
    - Added configurable `AlarmQueueCapacity` and `AlarmOverflowMode` (`ThrowAndAbort`, `SpoolToStorage`, `DropOldestWithWarning`) to isolate high-frequency alarm floods from standard request-response transaction routing (`TC_REL_01`–`TC_REL_17`).
    - Dedicated background spool worker using bounded channels to decouple persistent disk/network logging from the core dispatch loop (`TC_REL_21`, `TC_REL_22`).
    - Graceful worker drain contract: Decoupled from arbitrary timeouts to respect `AlarmSpoolDrainTimeout` until full completion (`TC_REL_26`, `TC_REL_29`).
    - Accurate accounting & forensics: Tracks in-flight cancellations as `InDoubt` and unprocessed alarms on shutdown, exposing `AlarmSpoolSummary` on `KableSession` and logging `ALARM_SPOOL_DRAIN_SUMMARY` trace events (`TC_REL_27`, `TC_REL_28`).
    - Cancellation token propagation: `OnAlarmOverflowAsync` receives cancellation token and respects `AlarmSpoolTimeout`, preventing orphan worker task leaks on session dispose (`TC_REL_23`–`TC_REL_25`).
  - **Stream Task Accumulation Defense (`KableSession.Stream.cs`)**:
    - Reused single-slot wait tasks in `GetStreamAsync` to eliminate memory and task growth under continuous streaming subscriptions.
    - Dedicated cancellation token source immediately drains and cancels pending channel waiters when the underlying stream breaks (`TC_REL_20`).
- **Session Industrial Reliability Test Suite (`SessionIndustrialReliabilityTests`)**:
  - 30 comprehensive industrial test cases (`TC_REL_01` to `TC_REL_30`) verifying edge-case concurrency, link failure recovery, worker leak prevention, and queue overflow behaviors.
- **BenchmarkDotNet Performance Validation Suite (`Kable.Benchmarks`)**:
  - Micro-benchmarks for Zero-GC validation, ASCII delimiter codecs, Modbus-TCP framing, and telemetry pipeline throughput.
- **Demo Dashboard & Telemetry Code Export (`DEMOApp`)**:
  - Enhanced industrial dashboard views with alarm monitoring panel, dynamic status indicators, and C# struct code export generator for telemetry models.

### Changed
- **Architectural Decomposition**:
  - Modularized `KableSession.cs` into focused partial classes: `KableSession.Lifecycle.cs`, `KableSession.Messaging.cs`, `KableSession.Loops.cs`, and `KableSession.Stream.cs`.
- **Packaging & Governance**:
  - Harmonized Apache-2.0 open-source licensing across all project files in `Directory.Build.props`.
  - Configured multi-target CI matrix (`.NET 10.0`, `.NET 8.0 LTS`) and automated build validation.

---

## [1.4.0] - 2026-09-23

### Added
- **Industrial Security & Process Guard (`Kable.Host`, `Kable.Grpc.Security`)**:
  - `GuardedProcessLauncher`: Hardened external process execution engine implementing `IProcessLauncher` with strict binary allowlisting, argument injection prevention, working directory checks, and process isolation.
  - `GrpcAuthInterceptor`: Bearer token authentication middleware for gRPC streaming transport.
  - `GrpcConcurrencyInterceptor`: Inbound connection and request concurrency throttle preventing edge broker saturation.
  - `SecurityOptions` & `BusyGuard`: Process mutual-exclusion guards and process host security configuration.
- **Enterprise UI Library (`Kable.UI.Wpf`)**:
  - Reusable WPF UI component and styling library inspired by modern Apple/iOS design language.
  - Clean Apple white theme, rounded DataGrid rows, custom titlebars, and segmented navigation.
  - `LiveInspectorView`: Master-Detail layout with dual live packet streams and split inspector.
  - `RawPacketLogStreamView`: Reverse-chronological streaming packet viewer (newest packets first) with search filtering and file export.
  - `AperiodicCommandConsole`: Interactive command console with automatic engineering-unit to raw hex converter sliders and real-time telemetry verification.
- **In-Memory Hardware Simulator & Packet Classification**:
  - Built-in hardware simulator engine with realistic pacing (600ms–1000ms streaming cadence).
  - Packet catalog categorizing and classifying inbound/outbound industrial telegrams.
- **Dynamic 7-Language Localization (i18n)**:
  - Runtime language switching across 7 languages: English (`en`), Korean (`ko`), Traditional Chinese (`zh-TW`), Simplified Chinese (`zh-CN`), Japanese (`ja-JP`), German (`de-DE`), and French (`fr-FR`).
  - Decoupled UI resource dictionary bindings for zero-restart localization.
- **Configuration & Telemetry Observability**:
  - `KableDeviceOptions` POCO record and `.UseOptions(options)` fluent builder extension for unified configuration injection.
  - `CommandDefinition` and `ScheduledCommandItem` abstractions unifying periodic telemetry polling and aperiodic command dispatch.
  - Industrial alarm lifecycle states, deadband telemetry filtering, and formatted HexDump packet tracing.
  - PCAP network packet capture and replay engine for offline protocol diagnostics.

---

## [1.3.1] - 2026-09-21

### Added
- **Multi-Language Documentation Engine**:
  - Modernized technical documentation portal built on Docsify with responsive navigation.
  - Interactive Mermaid.js architectural diagrams via `docsify-mermaid`.
  - Multilingual documentation support across 7 languages in `docs/{lang}/`.
  - Automated deployment workflow to GitHub Pages.
- **IPC & Profile Enhancements**:
  - Added NamedPipe IPC transport integration to the `KableSimple` async facade.
  - Added automated test cases for string profile clients, zero-allocation weak state subscriptions, and NamedPipe IPC.

### Changed
- Decomposed and decoupled `ProfileManager` for cleaner separation of concerns.
- Integrated `DefaultCommandTimeout` directly into the background periodic polling query loop.

### Fixed
- **Transport Test Suite Stabilization**:
  - Added `HardwareTransportTestCollection` disabling xUnit parallelization across TCP listener and Named Pipe test classes to eliminate OS port/pipe collision flakiness.
  - Ensured deterministic dynamic port selection and guaranteed `DisposeAsync` / broker shutdown in gRPC and MQTT integration tests.
  - Eliminated race conditions in session resilience and telemetry stream tests.

---

## [1.3.0] - 2026-09-18

### Added
- **Industrial Protocol Adapters**:
  - **`Kable.Modbus`**: Modbus-TCP master with MBAP zero-allocation framing, TransactionId pipelining, and async lifecycle management.
  - **`Kable.Melsec`**: Mitsubishi SLMP / MC Protocol 3E binary frame driver for Q/L/iQ-R PLCs.
  - **`Kable.Mqtt`**: High-performance telemetry publisher and subscriber built on `MQTTnet`.
  - **`Kable.OpcUa`**: OPC UA client node bridge built on official `OPCFoundation.NetStandard.Opc.Ua` stack with dynamic node browsing and value subscriptions.
  - **`Kable.Grpc`**: Full-duplex bidirectional streaming transport adapter using protocol buffer contracts (`kable_transport.proto`).
- **High-Speed Shared Memory IPC (`Kable.SharedMemory`)**:
  - Zero-copy lock-free ring buffer backed by `MemoryMappedFile` for ultra-low latency sub-millisecond IPC.
  - Dedicated waveform buffer for streaming analog sensor arrays and oscilloscope data.
- **Async Facade & Codec Templates (`KableSimple`)**:
  - `KableSimple` facade offering intuitive 3-line asynchronous device connectivity.
  - Resilient base codec templates in `Kable.Core`: `DelimitedFrameCodec` and `LengthFieldCodec`.
- **Standalone Visual Tooling (`Kable.ConfigStudio`)**:
  - Standalone WPF visual builder for zero-typo device configuration and TOML generation.
  - Live echo testing and real-time inspector for Modbus-TCP, Melsec SLMP, MQTT, and OPC UA.
- **Build & Optimization**:
  - Central `Directory.Build.props` enabling Tiered Compilation, Profile-Guided Optimization (PGO), and Release optimizations.
- **Documentation & Governance**:
  - `docs/06_INDUSTRIAL_HIGH_RELIABILITY_COMM_ROADMAP.md` covering 13 industrial protocols, fieldbus selection matrix, and determinism prerequisites.
  - Established open-source governance matrix and `THIRD_PARTY_LICENSES.md`.

### Changed
- Standardized all adapters with modern .NET best practices: DIP interfaces, Microsoft `IOptions` pattern with fail-fast validation, `ILogger` injection, and DI extensions.
- Introduced single outbound writer pump in session transport to prevent interleaved frame corruption.

### Fixed
- Fixed P0/P1 reliability defects in session routing, non-blocking DI resolution, and TOML parser fidelity.

---

## [1.2.0] - 2026-09-07

### Added
- **Weak-Coupled Telemetry Stream & State Bus (`Kable.Observability.DeviceTelemetryStream<T>`)**:
  - Lock-free, weak-coupling status streaming engine based on `Channel<T>` with `BoundedChannelFullMode.DropOldest`.
  - Solves memory leaks from standard C# `event EventHandler` and eliminates UI thread-marshalling bottlenecks.
  - Multi-consumer dynamic broadcast support with automatic conflation for high-frequency hardware telemetry.
- **Automated Modbus-RTU Framing & Zero-Allocation Codec (`Kable.Codecs.ModbusRtuCodec`)**:
  - `IProtocolCodec<ReadOnlyMemory<byte>>` implementation with automatic CRC-16 append on encode and automated frame validation on decode.

---

## [1.1.0] - 2026-09-07

### Added
- **Industrial Checksum & CRC Engine (`Kable.Core.Checksums`)**:
  - High-performance, zero-allocation (`ReadOnlySpan<byte>`) industrial integrity verification suite.
  - `Crc16Modbus`: 256-byte static LUT-based Modbus RTU CRC-16 (0xA001) with in-place buffer append and validation.
  - `Crc16Ccitt`: CRC-16 CCITT (0x1021 / XModem) for wafer aligners, robotic stages, and motor controllers.
  - `IndustrialChecksums`: Modbus ASCII LRC (2's complement), Barcode/RFID XOR BCC (Block Check Character), and Sum8 algorithms.
  - Full architectural documentation in `docs/05_INDUSTRIAL_CHECKSUMS.md` and complete unit test coverage in `Kable.Tests`.
- **QA Test Engineering Master Plan & Suite**:
  - Comprehensive QA master plan and gap analysis specifications in `docs/qa_test_engineering/`.
  - 21 new test cases covering extreme byte fragmentation, sliding window framing, multi-segment UTF-8 boundaries, and 100-concurrent FIFO request fairness.
  - Automated TCP RST injection, NamedPipe server crash, and SerialPort cable disconnection fault-injection tests.
  - Total automated test suite expanded to **96 tests with 100% pass rate**.
- **Robustness & Protocol Violation Defense**:
  - `AsciiLineCodec` now enforces `MaxFrameSize` limit (default 64KB) to prevent unbounded memory growth (OOM) under delimiter absence.
  - Added `ProtocolViolationException` for protocol framing violations.
  - Re-entrant thread-safe `DisposeAsync` across all transport connection contexts.

---

## [1.0.0] - 2026-09-04

### Added
- **Bedrock Transport Layer (`Kable.Transports`)**:
  - `TcpConnectionContext` and `TcpConnectionFactory` with zero-delay socket pipelines.
  - `TcpConnectionListener` for server-side socket acceptance.
  - `NamedPipeConnectionContext` and `NamedPipeConnectionFactory` for ultra-fast local IPC.
  - `SerialPortConnectionContext` and `SerialPortConnectionFactory` for industrial RS-232C hardware.
- **Protocol Codec Engine (`Kable.Codecs`)**:
  - Zero-allocation `AsciiLineCodec` supporting custom delimiters, encodings, and autonomous alarm recognition.
  - `IProtocolCodec<T>` abstraction supporting correlation IDs and out-of-band message separation.
- **Reactive Device Session (`Kable.Engine`)**:
  - `KableSession<T>` implementing `IDeviceSession<T>`.
  - Hybrid Transaction Router: automatic FIFO lock serialization for legacy ASCII devices vs. lock-free interleaved multiplexing for correlation ID protocols.
  - RSocket-style interactions: `RequestAsync<T>`, `SendAsync`, `Stream`, and out-of-band `SendUrgentAsync`.
  - Fail-Fast safety policy: immediate dispatch of `DeviceDisconnectedException` upon link termination.
- **Tri-Stream Observability (`Kable.Observability`)**:
  - `CommObserver` with three independent bounded ringbuffers (`PeriodicTelemetry`, `AperiodicCommand`, `SpontaneousAlarm`).
  - `DropOldest` full mode preventing UI lagging under high-frequency telemetry floods.
- **Roslyn Incremental Source Generator (`Kable.Generators`)**:
  - `[DeviceCommand]` declarative attribute generating zero-allocation `IDeviceWireCommand` implementations.
  - Multi-parameter template string interpolation.
- **Dependency Injection & Fluent Builder (`Kable.Extensions`)**:
  - Fluent `KableClientBuilder<T>` for 3-line session initialization.
  - `AddKable()` and `AddKableSession<T>()` service extensions for Microsoft.Extensions.DependencyInjection.
- **Multi-Targeting**: Native cross-compilation support for `.NET 10.0`, `.NET 8.0 (LTS)`, and `.NET Standard 2.0`.
