# 진행 기록

2026-12-21 | 준비 | 기존 FW·WinForms에서 firmware/·hmi/ 구성, hmi 빌드·시험 33/33 통과, FW 구문 검사 통과 | ModbusMasterTests 재작성, CubeMX에 FreeRTOS·Modbus 추가, 문서 .NET 8/NModbus → .NET 10/자체 Modbus 정리
2026-12-21 | ENV 가짜 Modbus 슬레이브(Hmi.Tests/fakes/FakeModbusSlave.cs, ITransport, TCP/RTU, Inverter 맵, 결함 6종) | 빌드 경고·오류 0, 시험 36/36 통과(자체 점검 3 추가) | ModbusMasterTests 본문 재작성, 마스터와 묶은 결함별 시험 미실행
2026-12-21 | TEST ModbusMaster (Hmi.Tests/ModbusMasterTests.cs 원본 17메서드·26건 이식) | 합격 26 / 불합격 0 (전체 62/62, 3회 연속) | 재시도 횟수 미검증(프레임 수 미계수), 끊김 1 s·재접속·실장치 RTU 미실행
2026-12-21 | TEST ModbusMaster 재시도 횟수 계수(RequestCount 단언 7곳·실행 12건 + 카운터 시험 1건) | 합격 13 / 불합격 0 (전체 63/63, 3회 연속) | retries 2 총 3회 송신 직접 미검증, 끊김 1 s·재접속·실장치 RTU 미실행
2026-12-21 | DEV WBS 6.1 통합 런처(main.py, tools/launcher/launcher.py·launch.toml·README.md) | dry-run 4단계 출력 종료 0, 키 누락·문법·타입 오류·파일 없음 종료 2, mock으로 sc 분기·포트 시간 초과 점검 | 실제 sc start/stop·Factory I/O·Release 빌드 미실행, Factory I/O 경로·인자 확인 필요, test_launcher.py는 rwh-test
2026-12-21 | TEST launcher WBS 6.1 (tools/launcher/test_launcher.py, L1~L7 17건 + L5b) | 합격 17 / 불합격 1 (D1 expectedFailure, 3회 연속 OK, 남는 자식 0) | D1 Windows Popen.wait() 가 Ctrl+C 로 안 깨짐(launcher.py:187, HMI 닫을 때까지 정리 지연), 실제 sc·Factory I/O·콘솔 Ctrl+C 사람 시험
2026-12-21 | DEV WBS 5.x HMI PLC 통신 첫 화면(IPlcView·PlcPresenter·MainForm·Program) | Debug 빌드 경고·오류 0, 시험 63/63, 스크래치 FakeModbusSlave 점검(읽기·쓰기·E27·끊김·E26 3회·재연결·해제) 통과 | PlcPresenter 시험은 rwh-test, 실제 CODESYS·Factory I/O 미연결, docs/interface.md 없음(주소 범위 Program.cs 상수), 화면 수동 확인 필요
2026-12-21 | TEST PlcPresenter WBS 5.x (Hmi.Tests/PlcPresenterTests.cs P1~P8 9건 + X1~X7 7건) | 합격 15 / 불합격 1 (전체 78 통과·1 Skip, 3회 연속, 신규 5 s) | D1 접속 중 해제 시 늦은 Open 연결 안 닫힘(PlcPresenter.cs:88, 경미, X6 Skip), Q1 Input 11 미정의 맵, Q2 끊김 1 s 기준 vs Program.cs 설정, 실제 CODESYS 미실행
