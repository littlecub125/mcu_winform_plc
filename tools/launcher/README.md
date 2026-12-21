# 통합 런처 (WBS 6.1)

`python main.py` 한 번으로 CODESYS 런타임 → Factory I/O → HMI 순서로 띄우고, HMI를 닫거나 Ctrl+C 하면 역순으로 정리한다.

## 사전 조건 (사람 작업)
- Python 3.11 이상 (tomllib). 추가 패키지 없음.
- PLC: CODESYS에서 부트 애플리케이션을 만들어 런타임(Control Win V3 - x64)에 넣어 둔다. 런처는 서비스와 502 포트만 확인한다.
- FW: CubeIDE로 보드에 플래시해 둔다. 런처는 COM 포트·보드를 확인하지 않는다.
- .NET SDK (HMI Release 빌드가 없으면 런처가 `dotnet build hmi/Hmi.App -c Release` 실행).

## 실행
```
python main.py              # 실행
python main.py --dry-run    # 명령·경로만 출력
python main.py --config 다른설정.toml
```
설정은 `tools/launcher/launch.toml` (상대 경로는 저장소 루트 기준).

종료 코드: 0 정상, 1 단계 실패, 2 설정 오류, 130 Ctrl+C.

## 관리자 권한
서비스가 멈춰 있으면 런처가 `sc start` 한다. 이때 접근 거부(오류 5)가 나면 관리자 권한 PowerShell에서 실행하거나, 서비스 시작 유형을 "자동"으로 바꿔 둔다. 런처가 켠 서비스만 종료 시 `sc stop` 하고, 원래 돌던 서비스는 건드리지 않는다.

## 확인 필요
- Factory I/O 설치 경로(`factoryio.exe`)와 장면 자동 열기/재생 명령줄 인자(`factoryio.args`). 비워 두면 건너뛰고 경고만 낸다.
- 502 포트가 열려도 PLC 애플리케이션이 RUN 상태라는 보장은 없다. CODESYS에서 직접 확인한다.
