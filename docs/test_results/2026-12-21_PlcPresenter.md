# 2026-12-21 PlcPresenter 시험 (WBS 5.x)

- 대상: hmi/Hmi.Core/ap/presenter/PlcPresenter.cs, IPlcView.cs (읽기만, 수정 없음)
- 시험: hmi/Hmi.Tests/PlcPresenterTests.cs (신규 16건: P1~P8 9건 + X1~X7 7건)
- 환경: FakePlcView(전용 UI 스레드 1개가 Post 큐 순서 실행, Post 밖 Show* = 위반 계수), FakeModbusSlave(tcp, unit 1)
- 설정: Input 10부터 6개, Holding 0부터 4개, 주기 50 ms, timeout 100 ms, retries 1, failLimit 3
- fakes 변경 (Hmi.Tests 안, 기존 동작 그대로): `MaxInFlight`(동시 요청 최댓값, P8용), `Define(area, addr, count)` (아래 Q1)
- 판정: 불합격 1 (결함 D1, 경미). 시험 X6은 Skip("결함 D1") 으로 둠. 수정 뒤 Skip 제거

## 실행 결과 (`dotnet test Hmi.Tests`)
| 회차 | 전체 | PlcPresenterTests만 |
|---|---|---|
| 1 | 실패 0, 통과 78, 건너뜀 1, 전체 79, 8 s | 통과 15, 건너뜀 1, 5 s |
| 2 | 실패 0, 통과 78, 건너뜀 1, 전체 79, 8 s | 통과 15, 건너뜀 1, 5 s |
| 3 | 실패 0, 통과 78, 건너뜀 1, 전체 79, 8 s | 통과 15, 건너뜀 1, 5 s |

기존 63 + 신규 16. 간헐 실패 0/3. X6을 Skip 없이 돌리면 1/1 실패: `해제 뒤 늦게 끝난 Open으로 연결이 열린 채 남음`.

## 항목별
| 항목 | 시험 | 결과 | 근거 |
|---|---|---|---|
| P1 연결·값 1 s 안 반영 | P1_Connect_... | 합격 | Connecting→"연결됨", Set 뒤 반영 69 ms |
| P2 쓰기 HR1=1234 | P2_Write_... | 합격 | slave.Get==1234, 다음 ShowRegisters HR1==1234, Error 0 |
| P3 무응답 3회 → 끊김 1회 | P3_NoResponse_... | 합격 | fault 뒤 Disconnected 696 ms, 송신 6~7(FC03 생략), 이후 300 ms 송신 증가 0, slave 닫힘 |
| P4 끊김 표시 | P4_Disconnect_... | 합격 | 60 ms, Disconnected 1회 |
| P5 예외 → ShowError만 | P5_ModbusException_... | 합격 | E27 3회 이상, Disconnected 0, 해제 뒤 Input10=777 반영, 마지막 상태 Connected |
| P6 해제·Closing → 정지 | P6_...(closing: False/True) | 합격 | Disconnected 뒤 300 ms 동안 View 호출 0, 송신 0, slave 닫힘 |
| P7 Show*는 Post 안 | 모든 시험 Dispose + P7_Mixed | 합격 | 위반 0 (16건 전부) |
| P8 겹침 없음 | P8_SlowerThanPeriod_... | 합격 | Delay 80 > 주기 50, 동시 쓰기 5회, MaxInFlight 1, 갱신 계속 |
| 연결 전 쓰기 | X1 | 합격 | "연결 안 됨", 송신 0 |
| 미정의 주소 쓰기 | X2 (HR10) | 합격 | E27, 폴링 계속, Disconnected 0 |
| 해제 뒤 재연결 | X3 | 합격 | 새 transport 값만 표시, Connected 2회 |
| 연결 중복 요청 | X4 | 합격 | factory 1회, Connecting 1회 |
| 접속 실패 | X5 | 합격 | "접속 실패" Disconnected, 다음 연결 정상 |
| 접속 중 해제 | X6 | 불합격 (D1) | 해제 뒤 slave.IsOpen == true |
| 성공 시 E26 수 0 | X7 | 합격 | 실패 2회 + 성공을 3번 반복, Disconnected 0 |

## 결함
### D1 접속 중 해제하면 늦게 끝난 연결이 열린 채 남음 (경미)
- 재현: X6의 Skip 제거 후 `dotnet test --filter X6`. OpenAsync가 ct를 무시하고 200 ms 뒤 끝나는 transport로 연결 → 바로 해제 → 400 ms 대기.
- 기대: Disconnected 표시 후 transport 닫힘. 실제: Disconnected 표시는 되지만 `slave.IsOpen == true` (폴링은 안 함).
- 원인 추정: PlcPresenter.cs:88 `await s.Transport.OpenAsync(ct)` 가 정상 완료되면 ct 취소 여부를 보지 않음. End(:189 CloseAsync)는 Open 완료 전에 이미 실행돼 닫을 것이 없었음.
- TcpTransport에서는 ConnectAsync 완료 ~ `conn = c` 사이의 짧은 창에서만 생김 → 드묾. 생기면 PLC 쪽에 연결 1개가 남음 (CODESYS 최대 연결 수 영향 가능).

## 질문 (기준 확인 필요, 결함 판정 보류)
- Q1 FakeModbusSlave 기본 맵에 Input 11이 없어 "Input 10부터 6개" FC04가 매번 예외 02 (E27). 시험에서는 `Define`으로 10~15를 정의했음. 실제 PLC 주소 맵(docs/interface.md 없음)과 Program.cs의 Input 0~7·Holding 0~7 중 무엇이 맞는지 확인 필요.
- Q2 끊김 판정 시간: 기준 "응답 200 ms·재시도 2회, 마지막 정상 응답 후 1 s". Program.cs:13 은 timeout 300 ms·retries 1·failLimit 3·주기 500 ms → 계산상 끊김 판정 약 1.8~2.3 s (3 × 2 × 300 ms + 주기). 기준값 200 ms·재시도 2회로도 3 × 3 × 200 = 1.8 s 로 1 s 불가. 이 기준이 PLC 링크에도 적용되는지 확인 필요. (시험 설정 100 ms·1회에서 측정 696 ms)

## 미실행 (사람)
- 실제 CODESYS Modbus TCP 서버 연결·주소 맵 확인, 케이블 뽑기 끊김 표시 시간, 재접속
- MainForm 화면 반영 1 s 이내 수동 확인

## D1 수정 (2026-12-21)
- PlcPresenter.RunAsync: OpenAsync 뒤 ct 취소됐으면 CloseAsync 후 종료
- X6 Skip 제거 → 79/79 통과 3회 연속(각 8 s)
- Q1: 앱은 실제 PLC 맵(Input/Holding 0~31 정의) 기준 0~7, 시험은 가짜 슬레이브 Define으로 10~15 → 둘 다 유지
- Q2(끊김 판정 1 s 기준을 PLC 링크에 적용할지): 사용자 결정 대기

## 끊김 판정 1 s 이내로 조정 (2026-12-21, 사용자 결정)
- Program.cs: 주기 500→200 ms, timeout 300→200 ms, 재시도 1→0, 실패한도 3 유지 (계산상 최대 800 ms)
- 신규 PlcTimingTests(앱과 같은 값, NoResponse): 측정 820~834 ms, 기준 1000 ms
- 전체 80/80 통과 3회 연속
- 위험: 여유 약 170 ms. 재시도 0이라 일시 지연 200 ms 3번 연속이면 끊김 판정
