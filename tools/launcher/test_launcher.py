"""WBS 6.1 통합 런처 시험 (L1~L7). 표준 라이브러리만.

실행: py -m unittest tools/launcher/test_launcher.py -v
- 실제 sc 는 절대 호출하지 않는다: launcher.run 은 모든 시험에서 호출 시 실패하도록 막고,
  sc_query/sc_start/sc_stop 은 mock.
- CODESYS 502 대신 시험 안 리스너(포트 0), service="".
- Factory I/O 자리: exe = sys.executable, args = [가짜 스크립트].
- HMI 자리: hmi.exe 는 가짜 스크립트(.py) 경로. launcher 는 spawn([exe]) 로 인자를 못 주므로
  spawn 래퍼가 [x.py] -> [sys.executable, x.py] 로 바꿔 실제 Popen 한다(.cmd 래퍼는 terminate 시
  손자 python 이 남아 쓰지 않음).
"""
import io
import os
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import launcher  # noqa: E402

TMP = Path(tempfile.mkdtemp(prefix="rwh_launcher_test_"))
FAKES = {
    "rwh_fake_forever.py": "import time\nwhile True: time.sleep(1)\n",
    "rwh_fake_ok2s.py": "import time, sys\ntime.sleep(2)\nsys.exit(0)\n",
    "rwh_fake_fail.py": "import sys\nsys.exit(1)\n",
}
for name, body in FAKES.items():
    (TMP / name).write_text(body, encoding="utf-8")

SPAWNED = []  # 시험 중 띄운 모든 Popen (자식 잔존 확인용)


def fake(name):
    return str(TMP / name)


def real_spawn(cmd):
    if cmd[0].endswith(".py"):
        cmd = [sys.executable] + list(cmd)
    p = subprocess.Popen(cmd)
    SPAWNED.append(p)
    return p


def toml_str(s):
    return '"' + str(s).replace("\\", "/") + '"'


def write_cfg(port, fio_exe="", fio_args=(), hmi_exe="", service="", wait_s=5,
              drop=None, raw=None):
    if raw is not None:
        text = raw
    else:
        lines = [
            "[launcher]", "stop_timeout_s = 3",
            "[codesys]", f"service = {toml_str(service)}", 'host = "127.0.0.1"',
            f"port = {port}", f"wait_s = {wait_s}",
            "[factoryio]", f"exe = {toml_str(fio_exe)}", 'scene = ""',
            "args = [" + ", ".join(toml_str(a) for a in fio_args) + "]",
            "[hmi]", f"exe = {toml_str(hmi_exe)}", "build_if_missing = false",
            'project = "hmi/Hmi.App"',
        ]
        if drop:
            lines = [l for l in lines if not l.startswith(drop)]
        text = "\n".join(lines) + "\n"
    path = Path(tempfile.mkstemp(suffix=".toml", dir=TMP)[1])
    path.write_text(text, encoding="utf-8")
    return path


class Listener:
    """가짜 502: 포트 0 바인드, accept 후 바로 닫음."""

    def __init__(self):
        self.sock = socket.socket()
        self.sock.bind(("127.0.0.1", 0))
        self.sock.listen(16)
        self.port = self.sock.getsockname()[1]
        self.sock.settimeout(0.2)
        self.stop = False
        self.t = threading.Thread(target=self._loop, daemon=True)
        self.t.start()

    def _loop(self):
        while not self.stop:
            try:
                c, _ = self.sock.accept()
                c.close()
            except OSError:
                pass

    def close(self):
        self.stop = True
        self.t.join(2)
        self.sock.close()


def closed_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def forbid_run(cmd):
    raise AssertionError(f"실제 외부 명령 호출 금지: {cmd}")


class LauncherTest(unittest.TestCase):
    def setUp(self):
        self.listener = None
        self.spawn = mock.Mock(side_effect=real_spawn)
        self.sc_query = mock.Mock(side_effect=AssertionError("sc_query 예상 밖 호출"))
        self.sc_start = mock.Mock(side_effect=AssertionError("sc_start 예상 밖 호출"))
        self.sc_stop = mock.Mock(return_value=0)
        for name in ("spawn", "sc_query", "sc_start", "sc_stop"):
            p = mock.patch.object(launcher, name, getattr(self, name))
            p.start()
            self.addCleanup(p.stop)
        p = mock.patch.object(launcher, "run", forbid_run)
        p.start()
        self.addCleanup(p.stop)
        self.n_spawned = len(SPAWNED)

    def tearDown(self):
        if self.listener:
            self.listener.close()
        alive = [p for p in SPAWNED[self.n_spawned:] if p.poll() is None]
        for p in alive:  # 다음 시험을 위해 치우되, 시험은 실패로 남긴다
            p.kill()
            p.wait(5)
        self.assertEqual(alive, [], "런처가 정리하지 않은 자식 프로세스")

    def listen(self):
        self.listener = Listener()
        return self.listener.port

    def main(self, *argv):
        buf = io.StringIO()
        t0 = time.monotonic()
        with redirect_stdout(buf):
            code = launcher.main(list(argv))
        self.elapsed = time.monotonic() - t0
        self.out = buf.getvalue()
        sys.__stdout__.write(f"\n  [{self.id().split('.')[-1]}] code={code} {self.elapsed:.2f}s\n")
        return code

    def spawned_cmds(self):
        return [c.args[0] for c in self.spawn.call_args_list]

    # L1 정상
    def test_L1_normal(self):
        cfg = write_cfg(self.listen(), fio_exe=sys.executable,
                        fio_args=[fake("rwh_fake_forever.py")], hmi_exe=fake("rwh_fake_ok2s.py"))
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 0, self.out)
        self.assertEqual(len(SPAWNED) - self.n_spawned, 2)
        fio, hmi = SPAWNED[self.n_spawned:]
        self.assertIsNotNone(fio.poll(), "FIO 정리 안 됨")
        self.assertEqual(hmi.returncode, 0)
        self.assertGreaterEqual(self.elapsed, 1.8)
        self.assertIn("[정리] Factory I/O 종료", self.out)

    # L2 포트 시간 초과
    def test_L2_port_timeout(self):
        cfg = write_cfg(closed_port(), fio_exe=sys.executable,
                        fio_args=[fake("rwh_fake_forever.py")], hmi_exe=fake("rwh_fake_ok2s.py"),
                        wait_s=2)
        code = self.main("--config", str(cfg))
        self.assertNotEqual(code, 0)
        self.assertEqual(code, 1)
        self.assertLess(self.elapsed, 3.0)
        self.assertIn("[CODESYS] 실패", self.out)
        self.spawn.assert_not_called()

    # L3 FIO exe 없음
    def test_L3_fio_missing(self):
        cfg = write_cfg(self.listen(), fio_exe=str(TMP / "no_such_factoryio.exe"),
                        hmi_exe=fake("rwh_fake_ok2s.py"))
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 1, self.out)
        self.assertIn("[FactoryIO] 실패: 실행 파일 없음", self.out)
        self.spawn.assert_not_called()

    # L4 HMI 즉시 종료 코드 1
    def test_L4_hmi_exit1(self):
        cfg = write_cfg(self.listen(), fio_exe=sys.executable,
                        fio_args=[fake("rwh_fake_forever.py")], hmi_exe=fake("rwh_fake_fail.py"))
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 1, self.out)
        self.assertIn("[HMI] 실패: 종료 코드 1", self.out)
        fio = SPAWNED[self.n_spawned]
        self.assertIsNotNone(fio.poll(), "FIO 정리 안 됨")

    # L5 HMI 실행 중 Ctrl+C
    def test_L5_ctrl_c(self):
        order = []

        def spawn_kbi(cmd):
            p = real_spawn(cmd)
            if cmd[0].endswith(".py"):  # HMI: poll() 대기 루프 첫 호출에서 Ctrl+C 주입
                orig_poll = p.poll
                state = {"first": True}

                def poll():
                    if state["first"]:
                        state["first"] = False
                        time.sleep(0.5)
                        raise KeyboardInterrupt
                    return orig_poll()
                p.poll = poll
            orig_term = p.terminate
            p.terminate = lambda: (order.append(p.pid), orig_term())
            return p

        self.spawn.side_effect = spawn_kbi
        cfg = write_cfg(self.listen(), fio_exe=sys.executable,
                        fio_args=[fake("rwh_fake_forever.py")], hmi_exe=fake("rwh_fake_forever.py"))
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 130, self.out)
        fio, hmi = SPAWNED[self.n_spawned:]
        self.assertEqual(order, [hmi.pid, fio.pid], "역순 정리 아님")
        self.assertIsNotNone(fio.poll())
        self.assertIsNotNone(hmi.poll())
        self.assertLess(self.out.index("[정리] HMI"), self.out.index("[정리] Factory I/O"))

    # L5b 실제 SIGINT 경로: 결함 D1 회귀 시험 (Windows 에서 timeout 없는 Popen.wait() 는 SIGINT 로 깨지지 않음 → poll 루프로 수정).
    def test_L5b_real_sigint_during_hmi_wait(self):
        import signal
        slow = TMP / "rwh_fake_sleep4.py"
        slow.write_text("import time\ntime.sleep(4)\n", encoding="utf-8")
        cfg = write_cfg(self.listen(), fio_exe=sys.executable,
                        fio_args=[fake("rwh_fake_forever.py")], hmi_exe=str(slow))
        timer = threading.Timer(0.5, lambda: signal.raise_signal(signal.SIGINT))
        timer.start()
        code = self.main("--config", str(cfg))
        timer.join()
        self.assertEqual(code, 130, self.out)
        self.assertLess(self.elapsed, 2.0, "Ctrl+C 후 HMI 종료까지 정리가 지연됨")

    # L6 서비스 제어 (sc 는 mock)
    def _svc_cfg(self):
        return write_cfg(self.listen(), service="FAKE_SVC", hmi_exe=fake("rwh_fake_ok2s.py"))

    def test_L6a_query_access_denied(self):
        self.sc_query.side_effect = None
        self.sc_query.return_value = (5, None)
        code = self.main("--config", str(self._svc_cfg()))
        self.assertEqual(code, 1)
        self.assertIn("관리자 권한", self.out)
        self.sc_start.assert_not_called()
        self.sc_stop.assert_not_called()
        self.spawn.assert_not_called()

    def test_L6b_start_access_denied(self):
        self.sc_query.side_effect = None
        self.sc_query.return_value = (0, "STOPPED")
        self.sc_start.side_effect = None
        self.sc_start.return_value = 5
        code = self.main("--config", str(self._svc_cfg()))
        self.assertEqual(code, 1)
        self.assertIn("관리자 권한", self.out)
        self.sc_stop.assert_not_called()
        self.spawn.assert_not_called()

    def test_L6c_already_running(self):
        self.sc_query.side_effect = None
        self.sc_query.return_value = (0, "RUNNING")
        code = self.main("--config", str(self._svc_cfg()))
        self.assertEqual(code, 0, self.out)
        self.sc_start.assert_not_called()
        self.sc_stop.assert_not_called()

    def test_L6d_race_1056(self):
        # 조회 때 STOPPED, sc start 시 이미 실행 중(1056) -> 런처가 켠 것 아님
        self.sc_query.side_effect = None
        self.sc_query.return_value = (0, "STOPPED")
        self.sc_start.side_effect = None
        self.sc_start.return_value = 1056
        code = self.main("--config", str(self._svc_cfg()))
        self.assertEqual(code, 0, self.out)
        self.sc_stop.assert_not_called()

    def test_L6e_launcher_started(self):
        self.sc_query.side_effect = None
        self.sc_query.return_value = (0, "STOPPED")
        self.sc_start.side_effect = None
        self.sc_start.return_value = 0
        code = self.main("--config", str(self._svc_cfg()))
        self.assertEqual(code, 0, self.out)
        self.sc_stop.assert_called_once_with("FAKE_SVC")

    def test_L6f_launcher_started_then_hmi_fail(self):
        self.sc_query.side_effect = None
        self.sc_query.return_value = (0, "STOPPED")
        self.sc_start.side_effect = None
        self.sc_start.return_value = 0
        cfg = write_cfg(self.listen(), service="FAKE_SVC", hmi_exe=fake("rwh_fake_fail.py"))
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 1, self.out)
        self.sc_stop.assert_called_once_with("FAKE_SVC")

    # L7 설정
    def test_L7a_missing_key(self):
        cfg = write_cfg(self.listen(), drop="stop_timeout_s")
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 2)
        self.assertIn("launcher.stop_timeout_s", self.out)
        self.spawn.assert_not_called()

    def test_L7b_toml_syntax(self):
        cfg = write_cfg(0, raw="[launcher\nstop_timeout_s = = 5\n")
        code = self.main("--config", str(cfg))
        self.assertEqual(code, 2)
        self.assertIn("TOML 문법 오류", self.out)

    def test_L7c_type_bool_port(self):
        text = write_cfg(1).read_text(encoding="utf-8").replace("port = 1", "port = true")
        code = self.main("--config", str(write_cfg(0, raw=text)))
        self.assertEqual(code, 2)
        self.assertIn("타입 오류", self.out)

    def test_L7d_config_not_found(self):
        code = self.main("--config", str(TMP / "nope.toml"))
        self.assertEqual(code, 2)

    def test_L7e_dry_run_no_spawn(self):
        port_open = mock.Mock(return_value=True)
        with mock.patch.object(launcher, "port_open", port_open):
            cfg = write_cfg(closed_port(), service="FAKE_SVC", fio_exe=sys.executable,
                            fio_args=[fake("rwh_fake_forever.py")], hmi_exe=fake("rwh_fake_ok2s.py"))
            code = self.main("--config", str(cfg), "--dry-run")
        self.assertEqual(code, 0)
        self.assertEqual(self.spawn.call_count, 0)
        self.sc_query.assert_not_called()
        port_open.assert_not_called()
        self.assertIn("[HMI]", self.out)

    def test_L7f_repo_launch_toml_dry_run(self):
        # 저장소 기본 launch.toml 이 설정 검사를 통과하는지 (실행 없이)
        code = self.main("--dry-run")
        self.assertEqual(code, 0, self.out)
        self.spawn.assert_not_called()


if __name__ == "__main__":
    unittest.main()
