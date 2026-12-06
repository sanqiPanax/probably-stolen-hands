"""Smoke-test the es3 reader against every save on this machine."""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
from pshands import es3  # noqa: E402
from pshands.state import save_dir  # noqa: E402

ok = fail = 0
for p in sorted(save_dir().glob("save_*.es3")):
    try:
        data = es3.load_unwrapped(p)
        ps = data.get("playerStore", {}) if isinstance(data, dict) else {}
        print(f"OK   {p.name:40s} day={data.get('storeStation', {}).get('dayCounter')!s:>5} "
              f"cash={ps.get('playerCash')}")
        ok += 1
    except Exception as exc:  # noqa: BLE001
        print(f"FAIL {p.name:40s} {type(exc).__name__}: {exc}")
        fail += 1

print(f"\n{ok} ok / {fail} failed")
