# 기존 프로젝트에서 가져온 코드 (2026-12-21)

## firmware/ ← personal_project_fw/template/template (STM32H743, CubeIDE 1.7.0)
- 그대로: CubeMX 생성 코드(.ioc, Core 생성부, Drivers, FATFS, Middlewares, 링커 스크립트)
- 사용자 코드: `hw` 드라이버 전부(gpio, uart, spi, i2c, adc, pwm, qspi, sdmmc, rc522, fs90r, ssd1306, w25q64, sdmmc_diskio, protocol/dxl, Lib/fonts), `hw.c/hw.h/hw_def.h` 원본 그대로, `ap/thread/info`(UART CLI), `ap/util/log`
- 수정: `log.c` SD(FatFs) 저장 제거 → RAM 링 버퍼 1KB. `main.c` USER CODE에서 service 호출만 제거. `dxl.c`에 `#include "hw_def.h"` 1줄 추가(원본엔 include가 없어 한 번도 빌드 안 된 작성 중 파일)
- 제외: service(도어·서보 데모), status/system(빈 파일), Debug(빌드 산출물)
- .ioc는 원본 그대로. FreeRTOS·Modbus 슬레이브는 없음 → CubeMX 재설정은 사람 작업
- 검증: arm-none-eabi-gcc 14.2 `-fsyntax-only`로 Core/Src 25개·FATFS 오류 0 (경고는 dxl.c 미정의 static 함수뿐). 링크·실기 빌드는 안 함

## hmi/ ← personal_project_winform/template_winform (.NET 10, WinForms MVP)
- 네임스페이스 `SkeletonWinform` → `Hmi`, 프로젝트 Hmi.Core(net10.0) / Hmi.App(net10.0-windows) / Hmi.Tests(xUnit)
- Core: `hw/driver`(ITransport, SerialTransport, TcpTransport), `hw/device`(DeviceException, Modbus RTU/TCP 마스터·PDU·CRC·프레이머), `ap/util`(Log, AppInfo, AppPaths), `ap/presenter/IView`
- App: Theme, UiPost, 빈 MainForm, Program(로그·전역 예외 처리)
- Tests: ModbusFramer, ModbusPdu, TcpTransport, Log, Layering (33개 통과)
- 수정: ModbusMaster의 `For(DeviceDef)` 삭제, `ModbusArea` enum 분리, AppPaths 단순화(ProgramData/RwhHmi)
- 제외: Dynamixel 전체, 장치 XML 카탈로그, RAWTEST·Chart·ControlTable 화면, SIM, Modbus 슬레이브·서버, TcpServerTransport, Settings(config.json은 새로 작성), ScottPlot
- ModbusMasterTests는 SIM 장치에 묶여 있어 못 가져옴 → 가짜 슬레이브로 다시 작성 필요
