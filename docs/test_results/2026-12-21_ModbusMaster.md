# 2026-12-21 ModbusMasterTests 이식 (WBS 0.x)

- 대상: hmi/Hmi.Core/hw/device/modbus/ModbusMaster.cs (읽기만, 수정 없음)
- 시험: hmi/Hmi.Tests/ModbusMasterTests.cs (원본 SkeletonWinform.Tests/ModbusMasterTests.cs 이식)
- 환경: hmi/Hmi.Tests/fakes/FakeModbusSlave.cs (수정 없음), .NET 10, `dotnet test hmi/Hmi.sln`
- 판정: 합격 (결함 0)

## 실행 결과
| 회차 | 결과 |
|---|---|
| 1 | 실패 0, 통과 62, 전체 62, 8 s |
| 2 | 실패 0, 통과 62, 전체 62, 8 s |
| 3 | 실패 0, 통과 62, 전체 62, 8 s |

기존 36 + 신규 26 (원본 17 메서드: Theory 9개×2 + Fact 8개). 간헐 실패 0/3.

## 시험별 (verbosity=normal 측정값)
| 시험 | 건수 | 결과 | 시간 |
|---|---|---|---|
| ReadInputRegisters_ReturnsDefault | T2 | 합격 | 1 / 14 ms |
| WriteRegisters_ThenReadHolding | T2 | 합격 | 9 / 47 ms |
| WriteCoils_ThenReadBits | T2 | 합격 | 2 / 58 ms |
| UndefinedAddress_IllegalDataAddress_NotRetried | T2 | 합격 | 7 / 21 ms |
| WriteReadOnlyRegister_Rejected | F1 | 합격 | 4 ms |
| ExceptionFault_ReturnsCode | T2 | 합격 | 2 / 15 ms |
| ExceptionFault_WriteNotApplied | T2 | 합격 | 13 / 24 ms |
| NoResponse_RetriesThenTimeout | T2 | 합격 | 125 / 295 ms |
| WrongTransaction_DroppedAndCounted_ThenTimeout | T2 | 합격 | 59 / 145 ms |
| RtuCorruptCrc_Counted | F1 | 합격 | 136 ms |
| Disconnect_PendingFails | T2 | 합격 | 5 / 8 ms |
| LateRtuResponse_NotMistakenForNext | F1 | 합격 | 235 ms |
| LateRtuResponse_SameRequest_Accepted | F1 | 합격 | 84 ms |
| RtuCancelledDuringLateWait_LateResponseNotReturnedForNext | F1 | 합격 | 196 ms |
| SlowRtuSlave_RetriedResponses_NeverReturnedForOtherRequest | F1 | 합격 | 6 s |
| ConcurrentRequests_Serialized | F1 | 합격 | 15 ms |
| CountOutOfRange_RejectedBeforeSend | F1 | 합격 | 3 ms |
(시간: TCP / RTU)

## 셋업 변경 대응표 (단언·타이밍·이름 변경 없음)
| 원본 | 신규 |
|---|---|
| `Def = TestBoards.Inverter(tcp); Sim = new SimModbusDevice(Def); Transport = new SimTransport(Sim)` | `Sim = new FakeModbusSlave(tcp)`, `Transport => Sim` |
| `Master = ModbusMaster.For(Def, Transport, timeout ?? Timeout, retries)` | `new ModbusMaster(Sim, tcp ? new ModbusTcpFramer(1) : new ModbusRtuFramer(3, 19200), "인버터1", timeout ?? Timeout, retries)` |
| `new SimFault(SimFaultKind.X[, v])` | `new FakeFault(FakeFaultKind.X[, v])` |
| `r.Sim.Fault = default` | `r.Sim.Fault = FakeFault.None` |
| `Assert.Equal(new byte[] { 1 }, r.Sim.GetRaw(reset))` | `Assert.Equal(new ushort[] { 1 }, r.Sim.Get(ModbusArea.Coil, 0))` |
| `r.Sim.SetRaw(setFreq, [0x22, 0x11])` | `r.Sim.Set(ModbusArea.Holding, 1, 0x1122)` |
| `r.Sim.SetRaw(runCmd, [0x01, 0x00])` / `SetRaw(setFreq, [0x02, 0x00])` | `Set(Holding, 0, 1)` / `Set(Holding, 1, 2)` |
| `(ushort)freq.Addr` (Def 조회) | `const ushort freqAddr = 10` |

## 시험 공백 (원본 그대로 이식해 남은 것, 결함 아님)
- `*_NotRetried`, `NoResponse_RetriesThenTimeout`: 보낸 프레임 수를 세지 않아 재시도 횟수(E26/E27)를 실제로 검증하지 않음.
- 요구 기준 200 ms·재시도 2회 값으로의 응답 시간, 끊김 판정 1 s, 재접속 후 복구는 이 시험 범위 밖.
- TCP `CorruptCrc`, 비트 영역 경계값(2000/1968), 브로드캐스트(주소 0) 미검증.

## 보강: 재시도 횟수 계수 (WBS 0.x, 2026-12-21)
- 가짜 슬레이브에 `RequestCount` 추가 (`Write()` 맨 앞, open 확인 전, `Interlocked.Increment`). fault 종류·연결 상태 상관없이 Write 1회 = 1.
- retries 해석: `ModbusMaster.RequestAsync`의 `for (int attempt = 0; ; attempt++)` 와 `if (attempt >= retries) throw` (ModbusMaster.cs:154, :166) → retries = **추가 재시도 횟수**, 총 송신 = 1 + retries. 예외 메시지 "재시도 {retries}" 도 같은 뜻. docs/errors.md 없음 → 근거는 코드와 머리 주석(E26~E28)뿐.

| 시험 | 추가 단언 (요청 수) | 근거 | 결과 |
|---|---|---|---|
| UndefinedAddress_IllegalDataAddress_NotRetried (tcp/rtu) | 1 | E27 | 합격 x2 |
| WriteReadOnlyRegister_Rejected | 1 | E27 | 합격 |
| ExceptionFault_ReturnsCode (tcp/rtu) | 1 | E27 | 합격 x2 |
| ExceptionFault_WriteNotApplied (tcp/rtu) | 1 (뒤따르는 읽기 전) | E27 | 합격 x2 |
| NoResponse_RetriesThenTimeout (tcp/rtu, retries 1) | 1 + 1 = 2 | E26 | 합격 x2 |
| WrongTransaction_DroppedAndCounted_ThenTimeout (tcp/rtu, retries 0) | 1 | E28 | 합격 x2 |
| CountOutOfRange_RejectedBeforeSend | 0 | 송신 전 검증 | 합격 |
| FakeModbusSlaveTests.RequestCount_CountsEveryWrite_IncludingNoResponse (신규) | 정상 1 → NoResponse 후 2 | 카운터 자체 | 합격 |

- 전체: `dotnet test Hmi.sln` 63/63 통과, 3회 연속 (각 8 s).
- 깨뜨려 보기: NoResponse 기대값을 1로 바꾸자 `Expected: 1 / Actual: 2`, 2건 실패 (tcp·rtu) → 원복 후 63/63.
- 남은 공백: retries 2(요구 기준값)로 총 3회 송신은 직접 검증 안 함 (기존 retries 값 변경 금지). Late*/SlowRtu*/Concurrent* 미계수.
