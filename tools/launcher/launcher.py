"""PRJ-RWH 통합 런처: CODESYS -> Factory I/O -> HMI 순서로 띄우고, 끝나면 역순 정리.

표준 라이브러리만 사용. sc 호출(sc_query/sc_start/sc_stop)과 프로세스 실행(run/spawn)은
시험에서 mock 할 수 있도록 모듈 수준 함수로 둔다.
"""
import argparse
import re
import socket
import subprocess
import sys
import time
import tomllib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_CONFIG = ROOT / "tools" / "launcher" / "launch.toml"

EXIT_OK, EXIT_FAIL, EXIT_CONFIG, EXIT_INTERRUPT = 0, 1, 2, 130

ERROR_ACCESS_DENIED = 5
ERROR_SERVICE_ALREADY_RUNNING = 1056
PORT_POLL_S = 0.5  # 접속 시도 간격. 상한은 codesys.wait_s

# (섹션, 키, 허용 타입)
REQUIRED = [
    ("launcher", "stop_timeout_s", (int, float)),
    ("codesys", "service", str),
    ("codesys", "host", str),
    ("codesys", "port", int),
    ("codesys", "wait_s", (int, float)),
    ("factoryio", "exe", str),
    ("factoryio", "scene", str),
    ("factoryio", "args", list),
    ("hmi", "exe", str),
    ("hmi", "build_if_missing", bool),
    ("hmi", "project", str),
]

SERVICE_STATES = ("STOPPED", "START_PENDING", "STOP_PENDING", "RUNNING",
                  "CONTINUE_PENDING", "PAUSE_PENDING", "PAUSED")


class StepError(Exception):
    def __init__(self, step, reason):
        super().__init__(f"[{step}] 실패: {reason}")


class ConfigError(Exception):
    pass


# ---- 외부 호출 (mock 대상) ----

def run(cmd):
    """명령 실행 후 (종료 코드, 출력). sc 는 Win32 오류 코드를 종료 코드로 돌려준다."""
    p = subprocess.run(cmd, capture_output=True, text=True, errors="replace")
    return p.returncode, p.stdout + p.stderr


def sc_query(service):
    """(종료 코드, 상태 문자열 또는 None)"""
    code, out = run(["sc", "query", service])
    m = re.search(r"\b(" + "|".join(SERVICE_STATES) + r")\b", out)
    return code, (m.group(1) if m else None)


def sc_start(service):
    return run(["sc", "start", service])[0]


def sc_stop(service):
    return run(["sc", "stop", service])[0]


def spawn(cmd):
    return subprocess.Popen(cmd)


def port_open(host, port, timeout=1.0):
    try:
        with socket.create_connection((host, port), timeout=timeout):
            return True
    except OSError:
        return False


# ---- 설정 ----

def load_config(path):
    try:
        with open(path, "rb") as f:
            cfg = tomllib.load(f)
    except FileNotFoundError:
        raise ConfigError(f"설정 파일 없음: {path}")
    except tomllib.TOMLDecodeError as e:
        raise ConfigError(f"TOML 문법 오류: {e}")
    for sec, key, typ in REQUIRED:
        if key not in cfg.get(sec, {}):
            raise ConfigError(f"필수 키 없음: {sec}.{key}")
        val = cfg[sec][key]
        # bool 은 int 의 하위형이라 port 등에 true 가 들어가는 것을 막는다
        if not isinstance(val, typ) or (isinstance(val, bool) and typ is not bool):
            raise ConfigError(f"타입 오류: {sec}.{key} = {val!r}")
    return cfg


def resolve(p):
    path = Path(p)
    return path if path.is_absolute() else ROOT / path


def factoryio_cmd(fio):
    cmd = [str(resolve(fio["exe"]))]
    if fio["scene"]:
        cmd.append(str(resolve(fio["scene"])))
    return cmd + [str(a) for a in fio["args"]]


def build_cmd(hmi):
    return ["dotnet", "build", str(resolve(hmi["project"])), "-c", "Release"]


# ---- 단계 ----

def start_codesys(c, cleanup):
    svc = c["service"]
    if svc:
        code, state = sc_query(svc)
        if code == ERROR_ACCESS_DENIED:
            raise StepError("CODESYS", "서비스 조회 접근 거부(오류 5). 관리자 권한 PowerShell에서 실행하거나 서비스를 자동 시작으로 설정")
        if code != 0 or state is None:
            raise StepError("CODESYS", f"서비스 조회 실패(sc 코드 {code}): {svc}")
        if state != "RUNNING":
            code = sc_start(svc)
            if code == ERROR_ACCESS_DENIED:
                raise StepError("CODESYS", "서비스 시작 접근 거부(오류 5). 관리자 권한 PowerShell에서 실행하거나 서비스를 자동 시작으로 설정")
            if code not in (0, ERROR_SERVICE_ALREADY_RUNNING):
                raise StepError("CODESYS", f"sc start 실패(코드 {code})")
            if code == 0:  # 런처가 켠 경우에만 종료 시 끈다
                cleanup.append(("CODESYS 서비스", lambda: sc_stop(svc)))
            print(f"[CODESYS] 서비스 시작 요청: {svc}")
        else:
            print("[CODESYS] 서비스 이미 실행 중 (종료 시 건드리지 않음)")
    deadline = time.monotonic() + c["wait_s"]
    while not port_open(c["host"], c["port"]):
        if time.monotonic() >= deadline:
            raise StepError("CODESYS", f"{c['host']}:{c['port']} 가 {c['wait_s']} s 안에 열리지 않음")
        time.sleep(PORT_POLL_S)
    print(f"[CODESYS] {c['host']}:{c['port']} 접속 확인 (PLC 앱 RUN 여부는 별도)")


def start_factoryio(fio, cleanup):
    if not fio["exe"]:
        print("[FactoryIO] 경고: factoryio.exe 비어 있음 -> 건너뜀")
        return
    exe = resolve(fio["exe"])
    if not exe.is_file():
        raise StepError("FactoryIO", f"실행 파일 없음: {exe}")
    try:
        p = spawn(factoryio_cmd(fio))
    except OSError as e:
        raise StepError("FactoryIO", str(e))
    cleanup.append(("Factory I/O", p))
    print(f"[FactoryIO] 시작 (pid {p.pid})")


def run_hmi(hmi, cleanup):
    exe = resolve(hmi["exe"])
    if not exe.is_file():
        cmd = build_cmd(hmi)
        if not hmi["build_if_missing"]:
            raise StepError("HMI", f"실행 파일 없음: {exe}. 먼저 빌드: {' '.join(cmd)}")
        print(f"[HMI] 실행 파일 없음 -> 빌드: {' '.join(cmd)}")
        try:
            code, out = run(cmd)
        except OSError as e:
            raise StepError("HMI", f"dotnet 실행 불가: {e}")
        if code != 0 or not exe.is_file():
            print(out[-2000:])
            raise StepError("HMI", f"빌드 실패(코드 {code}) 또는 산출물 없음: {exe}")
    try:
        p = spawn([str(exe)])
    except OSError as e:
        raise StepError("HMI", str(e))
    cleanup.append(("HMI", p))
    print(f"[HMI] 시작 (pid {p.pid}), 종료 대기")
    while (code := p.poll()) is None:  # Windows에선 timeout 없는 wait()가 Ctrl+C에 안 깨어남
        time.sleep(0.2)
    print(f"[HMI] 종료 (코드 {code})")
    if code != 0:
        raise StepError("HMI", f"종료 코드 {code}")


def stop_all(cleanup, timeout):
    """띄운 것을 역순으로 정리. 항목은 (이름, Popen) 또는 (이름, 호출 가능)."""
    for name, item in reversed(cleanup):
        try:
            if callable(item):
                print(f"[정리] {name} 중지")
                item()
            elif item.poll() is None:
                print(f"[정리] {name} 종료")
                item.terminate()
                try:
                    item.wait(timeout)
                except subprocess.TimeoutExpired:
                    item.kill()
        except Exception as e:  # 정리 중 하나가 실패해도 나머지는 계속
            print(f"[정리] {name} 실패: {e}")
    cleanup.clear()


def dry_run(cfg):
    c, fio, hmi = cfg["codesys"], cfg["factoryio"], cfg["hmi"]
    print(f"[설정] 저장소 루트: {ROOT}")
    if c["service"]:
        print(f"[CODESYS] sc query \"{c['service']}\" -> RUNNING 아니면 sc start (런처가 켠 경우만 종료 시 sc stop)")
    else:
        print("[CODESYS] 서비스 제어 건너뜀")
    print(f"[CODESYS] TCP {c['host']}:{c['port']} 최대 {c['wait_s']} s 대기")
    if fio["exe"]:
        exe = resolve(fio["exe"])
        print(f"[FactoryIO] {factoryio_cmd(fio)}{'' if exe.is_file() else '  (파일 없음 -> 실패 예정)'}")
    else:
        print("[FactoryIO] exe 비어 있음 -> 건너뜀")
    exe = resolve(hmi["exe"])
    if exe.is_file():
        print(f"[HMI] {exe}")
    else:
        verb = "빌드" if hmi["build_if_missing"] else "빌드 안내 후 실패"
        print(f"[HMI] 파일 없음 -> {verb}: {' '.join(build_cmd(hmi))}")
        print(f"[HMI] 이후 실행: {exe}")
    print(f"[정리] 역순 terminate -> {cfg['launcher']['stop_timeout_s']} s 뒤 kill")


def main(argv=None):
    ap = argparse.ArgumentParser(description="PRJ-RWH 통합 런처")
    ap.add_argument("--config", default=str(DEFAULT_CONFIG))
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args(argv)

    try:
        cfg = load_config(resolve(args.config))
    except ConfigError as e:
        print(f"[설정] 실패: {e}")
        return EXIT_CONFIG

    if args.dry_run:
        dry_run(cfg)
        return EXIT_OK

    cleanup = []
    try:
        start_codesys(cfg["codesys"], cleanup)
        start_factoryio(cfg["factoryio"], cleanup)
        run_hmi(cfg["hmi"], cleanup)
        return EXIT_OK
    except StepError as e:
        print(e)
        return EXIT_FAIL
    except KeyboardInterrupt:
        print("[정리] Ctrl+C")
        return EXIT_INTERRUPT
    finally:
        stop_all(cleanup, cfg["launcher"]["stop_timeout_s"])


if __name__ == "__main__":
    sys.exit(main())
