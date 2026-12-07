# TCP 라이브러리 성능 비교

## 목적과 범위

Kable, TouchSocket (콜백 어댑터 및 `WaitingClient`), SuperSocket, DotNetty와 .NET 기본 API로 동일한 ASCII 요청–응답 작업을 실행한다.
이는 실제 라이브러리를 사용하는 애플리케이션 수준 비교이며, 엔진 내부 처리나 물리 장비 지연을 분리한 측정이 아니다.
프로덕션 패키지에는 비교 대상의 의존성을 추가하지 않는다.

| 대상 | 고정 패키지 버전 | 사용 경로 |
| --- | --- | --- |
| Kable | 현재 저장소 소스 | KableSimple / QueryAsync |
| .NET 기본 API | .NET 런타임 | TcpClient / NetworkStream / StreamReader |
| TouchSocket | 4.3.11 | TcpClient / Received + 벤치마크의 LF 파서·응답 큐 |
| TouchSocketWaiting | 4.3.11 | TcpClient + TerminatorPackageAdapter("\n") + CreateWaitingClient / SendThenResponseAsync |
| SuperSocket.Client | 2.1.0 | EasyClient / LF 필터 / 지속 수신 콜백 + 응답 큐 |
| DotNetty.Transport·Codecs | 0.7.6 | Bootstrap / LineBasedFrameDecoder / StringDecoder·Encoder + 응답 큐 |

2026-10-30 실행은 위 5개 클라이언트(TouchSocketWaiting 제외)로 수행했으며, 2026-12-07 실행부터 `TouchSocketWaiting`을 포함한 6개 클라이언트를 비교한다.
TouchSocket·DotNetty의 응답 큐, TouchSocketWaiting 어댑터와 SuperSocket 필터·응답 큐 코드는 `tests/Kable.Comparison.Benchmarks/Adapters/`에 공개한다.
기본 API는 읽기 쉬운 StreamReader 구현이며, 최적화된 Socket/Pipelines 구현의 성능 상한을 뜻하지 않는다.
Kable의 응답 라우팅·타임아웃 계약과 다른 구현의 기능은 완전히 같지 않다.

## 공통 조건

- 로컬 IPv4 TCP 에코 서버, ASCII, LF 한 바이트 종결자, 양쪽 NoDelay=true.
  SuperSocket은 SocketConnector의 기본 NoDelay=true를 사용한다.
- 페이로드 32/256/1024바이트. 바이트 수는 LF를 제외한다. 요청과 응답은 같은 내용이다.
- 연결 1/16/64개. 연결당 미완료 요청은 정확히 한 개이며, 연결끼리는 동시에 동작한다.
- 연결 유지·요청마다 즉시 송신. TLS, 로깅, 재연결, 디스크·UI 처리는 제외한다.
- DotNetty 연결들은 최대 4개의 이벤트 루프 스레드를 공유한다.
- 연결은 순차 생성한다. 원시 결과의 ConnectBatchMs는 전체 연결 준비 시간으로,
  라이브러리 초기화·이벤트 루프 준비를 포함하며 순수 네트워크 연결 지연은 아니다.
- 연결 준비와 워밍업은 본 측정에서 제외한다. 모든 실제 응답의 내용을 검증한다.
- 기본 시나리오당 총 요청 목표는 10,000개다. 연결별 동일 작업 수를 위해 올림하므로
  16/64개 연결에서는 실제 작업 수가 목표보다 커질 수 있다. Operations에 실제 개수를 기록한다.
- 연결별 워밍업 200회. 라이브러리별 별도 프로세스를 3회 실행하며 순서를 고정 시드로 섞는다.
  각 프로세스는 9개 시나리오를 순서대로 실행하므로 시나리오마다 새 프로세스는 아니다.

## 측정값과 해석

| 측정값 | 의미 |
| --- | --- |
| MeanUs, P50Us, P95Us, P99Us | 요청 API 진입부터 응답 반환까지 관측한 개별 요청 시간 |
| RequestsPerSecond | 전체 완료 요청 수 / 동시 요청 구간의 벽시계 시간 |
| AllocatedBytesPerOperation | 프로세스 전체 관리 힙 할당 증가량 / 전체 완료 요청 수 |
| CpuMs | 측정 구간의 프로세스 CPU 시간 합계; 다중 코어에서 벽시계보다 클 수 있음 |
| Gen0/1/2 | 측정 구간의 세대별 GC 횟수 증가량 |

할당량은 `GC.GetTotalAllocatedBytes(true)`를 사용하여 비동기 작업의 다른 스레드를 포함한다.
할당·CPU·GC에는 같은 프로세스에 있는 모의 서버와 측정 작업 생성 비용도 포함된다.
샘플 배열은 미리 생성한다. 문자열 변환과 요청별 송신 버퍼 생성은 각 구현의 측정 비용에 포함한다.
네이티브 메모리·상주 메모리·엔진 단독 할당량을 나타내지 않는다. 0-GC 증명에 사용할 수 없다.

Markdown은 3회 결과의 열별 중앙값이다. 개별 실행의 p99 중앙값은 모든 실행의 샘플을
합친 p99가 아니며 신뢰구간도 아니다. 원시 JSON·CSV에는 실행별 값을 보존한다.
CPU ms는 짧은 측정에서 해상도가 낮다. 작은 차이로 우열을 확정하지 않는다.
루프백·동일 프로세스 서버 특성과 장비 응답 지연 부재로 인해 실설비 성능을 대표하지 않는다.

## 실행

저장소 루트의 PowerShell에서 실행한다. 비교 실행 중에는 빌드·테스트·다른 벤치마크를 병행하지 않는다.

```powershell
dotnet test tests/Kable.Tests/Kable.Tests.csproj -c Release --filter FullyQualifiedName~ComparisonTests
dotnet run --project tests/Kable.Comparison.Benchmarks -c Release -- --iterations 100 --warmup 10 --rounds 1 --output artifacts/library-comparison-smoke
dotnet run --project tests/Kable.Comparison.Benchmarks -c Release --no-build -- --iterations 10000 --warmup 200 --rounds 3 --output artifacts/library-comparison
```

출력: `results.md`, `results.csv`, `results.json`, `environment.json`, 라이브러리·실행별 JSON.
환경 파일에는 OS·런타임·CPU 식별자·논리 프로세서 수·GC 모드·패키지 어셈블리 버전을 기록한다.
에코 불일치나 작업 실패는 실행을 실패시키며 순위표에 성공으로 포함하지 않는다.
각 시나리오는 3분의 제한 시간을 가진다. 완료된 정상 실행의 보고서만 비교한다.

## 정확성 검증

`tests/Kable.Tests/Cases/Benchmarks/ComparisonTests.cs`에서 다섯 클라이언트 모두의
분할 응답 복원, 원격 종료 시 대기 실패, 무응답 시 취소, 다중 연결의 실제 작업 수를 검증한다.
추가로 콜백 LF 파서가 한 번에 받은 여러 프레임과 부분 프레임을 올바로 보존하는지 검증한다.

## 다음 비교 범위

CID 다중화, 요청 중 알람·텔레메트리 수신, FIFO 타임아웃 후 늦은 응답,
장시간 메모리 증가, 실제 시리얼·공유 메모리는 이번 측정에 포함하지 않는다.
동일한 장애 정책을 구현하는 비용은 이 정상 경로 결과만으로 판단하지 않는다.

## 2026-10-30 실행 결과

- [전체 비교 표](results/2026-10-30/results.md)
- [135개 실행별 원시 CSV](results/2026-10-30/results.csv)
- [실행 환경과 어셈블리 버전](results/2026-10-30/environment.json)

Release 빌드, .NET 10.0.9 x64, Workstation GC, 논리 프로세서 12개 환경에서
5개 구현 × 9개 시나리오 × 3회, 총 135개 측정을 완료했다.
실제 요청 검증은 총 1,352,160건이며 워밍업 요청은 별도다.
이 결과는 전체 테스트가 끝난 뒤 벤치마크만 별도로 실행한 결과다.
측정기 소스는 `512561f` 커밋이며 빌드는 해당 커밋 직전에 수행했다.
기존 작업 트리의 KableExceptions.cs·KableLocalizer.cs 수정 두 개가 있는 상태로
빌드했으며, 비교 테스트 작업에서는 이 파일들을 변경하지 않았다.
정확성 테스트 21개를 포함한 Kable.Tests 465개가 통과했다.

32바이트·연결 1개에서 관측한 3회 중앙값:

| 구현 | p50 응답 시간 | 초당 요청 | 프로세스 전체 B/op |
| --- | ---: | ---: | ---: |
| .NET 기본 API | 29.3µs | 28,471 | 1,177 |
| Kable | 48.1µs | 17,349 | 3,175 |
| TouchSocket | 55.0µs | 16,694 | 1,072 |
| SuperSocket | 55.8µs | 14,977 | 1,752 |
| DotNetty | 80.6µs | 11,925 | 2,187 |

이 조건에서 Kable은 기본 API 구현보다 느리고 요청당 할당량도 높았다.
다른 세 프레임워크보다 낮은 p50이 관측됐지만 작은 차이의 우열이나 다른 부하까지
일반화하지 않는다. 다중 연결 결과는 전체 표에서 따로 확인해야 한다.
모든 구현이 정상 에코를 수행하는 측정이므로 Kable의 장애 계약이나 폴링·알람 기능의
가치를 평가한 결과는 아니다. 할당량에는 서버·측정 코드도 포함된다.

## 2026-12-07 실행 결과

- [전체 비교 표](results/2026-12-07/results.md)
- [162개 실행별 원시 CSV](results/2026-12-07/results.csv)
- [실행 환경과 어셈블리 버전](results/2026-12-07/environment.json)

Release 빌드, .NET 10.0.10 x64, Windows 10.0.22631, Workstation GC, 논리 프로세서 12개 환경에서
`TouchSocketWaiting`을 포함한 6개 구현 × 9개 시나리오 × 3회, 총 162개 측정을 완료했다.
실제 요청 검증은 총 1,622,592건이며 연결당 워밍업 200회는 별도다.
전체 테스트(`Kable.Tests` 551개 포함 7개 테스트 프로젝트) 통과 후 다른 빌드·벤치마크와 병행 없이 단독 실행했다(`Kable 1.11.0+8354f66`).

32바이트·연결 1개에서 관측한 3회 중앙값:

| 구현 | p50 응답 시간 | p95 응답 시간 | 초당 요청 | 프로세스 전체 B/op |
| --- | ---: | ---: | ---: | ---: |
| DotNet (.NET 기본 API) | 33.80µs | 100.40µs | 21,793 | 1,189 |
| Kable | 79.70µs | 145.70µs | 11,237 | 777 |
| SuperSocket | 115.80µs | 166.60µs | 8,332 | 1,753 |
| TouchSocketWaiting | 115.80µs | 183.70µs | 6,501 | 2,252 |
| TouchSocket | 119.90µs | 174.50µs | 6,740 | 1,081 |
| DotNetty | 112.50µs | 359.20µs | 3,843 | 2,118 |

주요 다중 연결·페이로드 하이라이트 (3회 중앙값):

| 시나리오 | 구현 | p50 응답 시간 | 초당 요청 | 프로세스 전체 B/op |
| --- | --- | ---: | ---: | ---: |
| 32B · 16연결 | DotNet | 146.40µs | 100,621 | 1,191 |
| 32B · 16연결 | Kable | 167.50µs | 87,233 | 777 |
| 32B · 16연결 | TouchSocket | 165.00µs | 77,829 | 1,073 |
| 32B · 16연결 | TouchSocketWaiting | 213.80µs | 61,928 | 2,240 |
| 1024B · 1연결 | DotNet | 34.70µs | 22,983 | 11,108 |
| 1024B · 1연결 | TouchSocket | 55.30µs | 16,354 | 10,994 |
| 1024B · 1연결 | Kable | 64.20µs | 10,907 | 7,720 |
| 1024B · 1연결 | TouchSocketWaiting | 84.30µs | 8,972 | 10,182 |

Kable은 모든 9개 시나리오에서 프로세스 전체 B/op가 가장 낮았으며(32B 777~779, 256B 2,344~2,347, 1024B 7,720~7,723 B/op),
1024B·64연결에서는 p50 962.30µs(53,758 req/s)로 DotNet(561.10µs, 93,994 req/s)·TouchSocket(590.30µs, 85,678 req/s)보다 느렸다.
할당량·처리량에는 동일 프로세스 모의 서버와 측정 하네스가 포함되므로 0-GC 증명이나 실설비 성능 일반화에 사용할 수 없다.

## Modbus TCP 비교 (Kable.Modbus vs FluentModbus)

- [Modbus 전체 비교 표](results/2026-12-07-modbus/modbus-results.md)
- [36개 실행별 원시 CSV](results/2026-12-07-modbus/modbus-results.csv)
- [실행 환경과 어셈블리 버전](results/2026-12-07-modbus/environment.json)

동일 루프백 TCP 모의 서버(`MockModbusTcpServer`)를 대상으로 FC03 Read Holding Registers를
`KableModbus`(`Kable.Modbus` 1.11.0 `ModbusTcpMaster`)와 `FluentModbus`(5.3.2 `ModbusTcpClient`)로 비교했다.
레지스터 `{1, 16, 100}`개 × 연결 `{1, 16}`개 × 3회, 시나리오당 5,000요청(연결당 워밍업 200회 별도), 총 36개 실행 · 180,144건 검증을 완료했다.

| 구현 | 레지스터 | 연결 | p50 응답 시간 | p95 응답 시간 | p99 응답 시간 | 초당 요청 | 프로세스 전체 B/op | CPU ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| FluentModbus | 1 | 1 | 103.40µs | 147.80µs | 187.30µs | 9,686 | 1,501 | 15.6 |
| KableModbus | 1 | 1 | 111.20µs | 172.20µs | 383.10µs | 7,175 | 1,626 | 453.1 |
| FluentModbus | 1 | 16 | 174.60µs | 246.90µs | 330.60µs | 73,517 | 1,504 | 140.6 |
| KableModbus | 1 | 16 | 205.90µs | 268.90µs | 461.60µs | 70,086 | 1,605 | 203.1 |
| FluentModbus | 16 | 1 | 100.20µs | 141.50µs | 178.40µs | 9,559 | 1,499 | 46.9 |
| KableModbus | 16 | 1 | 114.50µs | 161.70µs | 199.00µs | 8,722 | 1,679 | 125.0 |
| FluentModbus | 16 | 16 | 189.00µs | 355.10µs | 712.30µs | 51,560 | 1,503 | 203.1 |
| KableModbus | 16 | 16 | 182.40µs | 221.20µs | 291.40µs | 81,405 | 1,661 | 234.4 |
| FluentModbus | 100 | 1 | 90.10µs | 178.20µs | 353.50µs | 8,797 | 1,480 | 343.8 |
| KableModbus | 100 | 1 | 102.90µs | 151.60µs | 313.70µs | 8,578 | 2,015 | 562.5 |
| FluentModbus | 100 | 16 | 165.00µs | 241.10µs | 376.10µs | 82,221 | 1,480 | 500.0 |
| KableModbus | 100 | 16 | 456.80µs | 843.50µs | 1,767.60µs | 29,011 | 1,998 | 546.9 |

16레지스터·16연결에서는 `KableModbus`가 높은 처리량(81,405 vs 51,560 req/s)을 보였으나,
단일 연결과 100레지스터·16연결(29,011 vs 82,221 req/s, p50 456.80µs vs 165.00µs)에서는 `FluentModbus`가 더 빠르고
모든 조건에서 프로세스 전체 B/op(1,480~1,504 vs 1,605~2,015 B/op)도 더 낮았다.
루프백·동일 프로세스 모의 서버 측정이므로 실제 PLC 네트워크 지연이나 다중 슬레이브 환경을 대표하지 않는다.
