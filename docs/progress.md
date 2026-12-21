# 진행 기록

2026-12-21 | 준비 | 기존 FW·WinForms에서 firmware/·hmi/ 구성, hmi 빌드·시험 33/33 통과, FW 구문 검사 통과 | ModbusMasterTests 재작성, CubeMX에 FreeRTOS·Modbus 추가, 문서 .NET 8/NModbus → .NET 10/자체 Modbus 정리
2026-12-21 | ENV 가짜 Modbus 슬레이브(Hmi.Tests/fakes/FakeModbusSlave.cs, ITransport, TCP/RTU, Inverter 맵, 결함 6종) | 빌드 경고·오류 0, 시험 36/36 통과(자체 점검 3 추가) | ModbusMasterTests 본문 재작성, 마스터와 묶은 결함별 시험 미실행
2026-12-21 | TEST ModbusMaster (Hmi.Tests/ModbusMasterTests.cs 원본 17메서드·26건 이식) | 합격 26 / 불합격 0 (전체 62/62, 3회 연속) | 재시도 횟수 미검증(프레임 수 미계수), 끊김 1 s·재접속·실장치 RTU 미실행
2026-12-21 | TEST ModbusMaster 재시도 횟수 계수(RequestCount 단언 7곳·실행 12건 + 카운터 시험 1건) | 합격 13 / 불합격 0 (전체 63/63, 3회 연속) | retries 2 총 3회 송신 직접 미검증, 끊김 1 s·재접속·실장치 RTU 미실행
