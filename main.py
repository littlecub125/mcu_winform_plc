"""PRJ-RWH 통합 런처 진입점. 실제 동작은 tools/launcher/launcher.py."""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "tools" / "launcher"))
from launcher import main  # noqa: E402

if __name__ == "__main__":
    sys.exit(main())
