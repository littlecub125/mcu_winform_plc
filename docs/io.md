# PLC I/O·Modbus 주소 (RWH-IO-001 사본)

원본: PM 보드 아티팩트 "I/O·주소" 탭 (v0.1, 2026-12-11). 값은 제안이며 WBS 2.5·2.6에서 Factory I/O·CODESYS 화면으로 확정한다.
오프셋은 Modbus 프레임의 0 기준 주소, 표기는 관례적 5자리 번호 (40101 = 오프셋 100).

## 1. 구성

- PLC = Modbus TCP 서버 하나 (포트 502). Factory I/O와 WinForms가 클라이언트로 동시 접속.
- Factory I/O 드라이버: **Modbus TCP/IP Client** → 127.0.0.1:502, Slave ID 0 또는 255 (확인 필요).
- Factory I/O는 코일·홀딩 레지스터에만 쓸 수 있다. 그래서 센서 = 코일(FIO가 씀), 액추에이터 = 디스크리트 입력(FIO가 읽음).
- 변수: `GVL_IO`(Factory I/O 점), `GVL_HMI`(WinForms 레지스터). 로직은 GVL 변수만 쓰고, 주소는 CODESYS I/O 매핑 한 곳에서만 지정.

## 2. CODESYS ModbusTCP Server 설정 (현재 값 → 필요한 값)

| 항목 | 현재 | 필요 | 이유 |
|---|---|---|---|
| Discrete Bit Areas | 끔 | **켬** | 코일·디스크리트 입력을 별도 영역으로 |
| Coils | - | 16 (오프셋 0~15) | 센서 11점 + 여유 5 |
| Discrete Inputs | - | 16 (오프셋 0~15) | 액추에이터 9점 + 여유 7 |
| Holding Registers (%IW) | 32 | **118** (0~117) | WinForms 쓰기 100~117 |
| Input Registers (%QW) | 32 | **134** (0~133) | 크레인 목표 0, WinForms 읽기 100~133 |

개수는 오프셋 0부터의 총 개수. 홀딩 0~99, 입력 1~99는 미사용.

Factory I/O 드라이버 설정 (제안): Digital Inputs 오프셋 0 개수 11, Digital Outputs 오프셋 0 개수 9, Register Outputs 오프셋 0 개수 1, Read Digital = Inputs, Read Register = Input Registers.

## 3. 센서 (FIO → PLC, 코일 → CODESYS %IX)

| 오프셋 | 표기 | 변수 | 신호 | 비고 |
|---|---|---|---|---|
| 0 | 00001 | iAtEntry | 도착 센서 | 입고 컨베이어 끝 |
| 1 | 00002 | iLowBox | 높이 센서 하 | 낮은 상자 감지 |
| 2 | 00003 | iHighBox | 높이 센서 상 | 높은 상자 = 불량 |
| 3 | 00004 | iAtReject | 배출 확인 센서 | 불량 라인 통과 |
| 4 | 00005 | iAtLoad | 크레인 인계 센서 | 인계 위치 상자 |
| 5 | 00006 | iMovingX | 크레인 Moving X | 이동 중 ON |
| 6 | 00007 | iMovingZ | 크레인 Moving Z | 이동 중 ON |
| 7 | 00008 | iForkLeft | 포크 Left Limit | |
| 8 | 00009 | iForkMid | 포크 Middle Limit | |
| 9 | 00010 | iForkRight | 포크 Right Limit | |
| 10 | 00011 | iAtShip | 출하 통과 센서 | 출하 컨베이어 끝 |

## 4. 액추에이터 (PLC → FIO, 디스크리트 입력 ← CODESYS %QX)

| 오프셋 | 표기 | 변수 | 신호 | 비고 |
|---|---|---|---|---|
| 0 | 10001 | oEmitter | 투입기 | 상자 투입 |
| 1 | 10002 | oInConv | 입고 컨베이어 | |
| 2 | 10003 | oRejectDiv | 불량 배출기 | 불량 라인 전환 |
| 3 | 10004 | oForkLeft | 포크 Left | |
| 4 | 10005 | oForkRight | 포크 Right | |
| 5 | 10006 | oLift | 포크 Lift | |
| 6 | 10007 | oOutConv | 출고 컨베이어 | |
| 7 | 10008 | oRemoveReject | Remover (불량 끝) | |
| 8 | 10009 | oRemoveShip | Remover (출하 끝) | |

## 5. 크레인 목표 (PLC → FIO, 입력 레지스터 ← CODESYS %QW)

| 오프셋 | 표기 | 변수 | 타입 | 값 |
|---|---|---|---|---|
| 0 | 30001 | oCraneTarget | UINT | 1~54, 0 = 휴지 위치 (장면에서 확인) |

## 6. WinForms → PLC (홀딩 레지스터 → CODESYS %IW)

| 오프셋 | 표기 | 변수 | 값 |
|---|---|---|---|
| 100 | 40101 | Hmi.CmdCode | 1 시작 / 2 정지 / 3 해제 / 6 출고 / 7 원점복귀 / 8 비상정지 |
| 101 | 40102 | Hmi.CmdParam | 출고 로트 번호 |
| 102 | 40103 | Hmi.CmdSeq | 바뀔 때만 실행, 접속 직후 값 무시 |
| 103 | 40104 | Hmi.Heartbeat | 1초 정지 시 A15 |
| 104 | 40105 | Hmi.TagLot | 0 = 미등록 |
| 105 | 40106 | Hmi.TagSeq | 바뀌면 새 태그 |
| 106 | 40107 | Hmi.StmStatus | 0 정상 / 1 무응답 (A07) |
| 110–117 | 40111–40118 | Hmi.StepLimit[1..8] | S10·S20·S30·S40·S50·S110·S120·S130 시간 제한(초), 0 = 기본값, 1~120, S0에서만 반영 |

## 7. PLC → WinForms (입력 레지스터 ← CODESYS %QW)

| 오프셋 | 표기 | 변수 | 값 |
|---|---|---|---|
| 100 | 30101 | Sts.AckSeq | 처리한 명령 번호 |
| 101 | 30102 | Sts.CmdResult | 0 수락 / 1 거부 / 2 완료 / 3 실패 |
| 102 | 30103 | Sts.RejectReason | 1 운전 중 / 2 알람 중 / 3 재고 없음 / 4 만재 / 5 센서 ON / 6 알 수 없는 명령 |
| 110 | 30111 | Sts.State | S 번호 (0, 10 … 910) |
| 111 | 30112 | Sts.Alarm | 0 없음 / A 번호 |
| 112 | 30113 | Sts.PassCnt | 합격 누적 |
| 113 | 30114 | Sts.FailCnt | 불량·미등록 누적 |
| 114 | 30115 | Sts.Warn | 0 없음 / 1 W01 / 2 W02 |
| 115 | 30116 | Sts.WarnCnt | 새 경고마다 +1 |
| 120–125 | 30121–30126 | Sts.Rack[1..6] | 랙 로트, 0 = 빈 칸 |
| 130 | 30131 | Sts.SensorBits | bit0~10 = 3절 순서 |
| 131 | 30132 | Sts.ActuatorBits | bit0~8 = 4절 순서 |
| 132 | 30133 | Sts.CraneTarget | oCraneTarget 복사본 |
| 133 | 30134 | Sts.RackState | 2비트 × 6칸: 0 빈 / 1 예약 / 2 점유 / 3 확인 필요 |

WinForms 폴링: FC04 30101~30134 (34개) 한 번, FC16 40101~40107 쓰기. 시간 제한 40111~40118은 접속 시 1회.

## 8. 확인할 항목 (2.5·2.6)

- [ ] FIO가 코일에 쓴 센서 값을 PLC가 읽음 (BOOL 1점 왕복)
- [ ] 액추에이터를 디스크리트 입력에서 읽음 (Read Digital = Inputs)
- [ ] WinForms·FIO 동시 접속
- [ ] Slave ID 0/255 와 WinForms Unit ID
- [ ] 크레인 목표 레지스터 타입·범위 1~54
- [ ] 장면 실제 태그 이름·점 수 (드라이버 태그 CSV 내보내기와 대조)
- [ ] FIO 통신 끊김 감지 방법 (A14). 불가하면 센서 이상 감시로 대체

## 9. CODESYS I/O Mapping 입력표 (GVL_HMI)

`ModbusTCP_Server_Device` → I/O Mapping 탭 → 채널 펼침 → 해당 인덱스 줄 Variable 칸에 그대로 입력. 빈 인덱스는 비워 둔다.

Holding Registers (%IW, WinForms → PLC)

| 인덱스 | Variable |
|---|---|
| [100] | GVL_HMI.CmdCode |
| [101] | GVL_HMI.CmdParam |
| [102] | GVL_HMI.CmdSeq |
| [103] | GVL_HMI.Heartbeat |
| [104] | GVL_HMI.TagLot |
| [105] | GVL_HMI.TagSeq |
| [106] | GVL_HMI.StmStatus |
| [110]–[117] | GVL_HMI.StepLimit[1] … GVL_HMI.StepLimit[8] |

Input Registers (%QW, PLC → WinForms)

| 인덱스 | Variable |
|---|---|
| [100] | GVL_HMI.AckSeq |
| [101] | GVL_HMI.CmdResult |
| [102] | GVL_HMI.RejectReason |
| [110] | GVL_HMI.State |
| [111] | GVL_HMI.Alarm |
| [112] | GVL_HMI.PassCnt |
| [113] | GVL_HMI.FailCnt |
| [114] | GVL_HMI.Warn |
| [115] | GVL_HMI.WarnCnt |
| [120]–[125] | GVL_HMI.Rack[1] … GVL_HMI.Rack[6] |
| [130] | GVL_HMI.SensorBits |
| [131] | GVL_HMI.ActuatorBits |
| [132] | GVL_HMI.CraneTarget |
| [133] | GVL_HMI.RackState |
| [0] | GVL_IO.oCraneTarget (Factory I/O용) |

## 10. HMI 쪽 처리 (WBS 4.1, `hmi/Hmi.Core/ap/plc`)

- 주소·의미 표는 `PlcMap` 한 곳. 이 문서와 값이 달라지면 둘 다 고친다.
- 폴링: Input 100~133, Holding 100~117 (200 ms). 매 주기 Heartbeat(40104) +1.
- 명령: FC16으로 [CmdCode, CmdParam, CmdSeq]를 한 번에 씀. SeqNo는 세션마다 무작위 시작, 0 건너뜀. AckSeq == SeqNo면 완료, 2 s 넘으면 H03. 응답 대기 중엔 다른 명령을 막되 정지(2)·즉시 정지(8)는 바로 보냄.
- 알람 확인(Ack)은 HMI만 기록 (설비 동작 없음, PLC 변경 없음). 리셋은 명령 3.
- 단계 시간 제한 표시는 HMI 기본값 (StepLimit 40111~ 도입 전).
- 미해결: 랙별 입고 순번·시각은 IF-04에 없음 → 재고 탭은 로트·상태만 표시. PLC Rack[].InSeq 매핑(예: 30141~146) 여부 결정 필요.
