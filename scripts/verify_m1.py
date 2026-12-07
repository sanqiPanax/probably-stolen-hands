"""M1 acceptance check: does the live (in-memory) dump agree with the save file?

    python scripts/verify_m1.py [save-path]

Compares day/cash/rent/evidence/crime/reputation between:
  - the running mod  (127.0.0.1:47311, live memory)
  - the newest save   (pshands.state, on disk)
Prints a MATCH/DIFF table and exits non-zero on mismatch.
"""

import json
import socket
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
from pshands import state as state_mod  # noqa: E402

HOST, PORT = "127.0.0.1", 47311


def ask(op: str = "dump") -> dict:
    with socket.create_connection((HOST, PORT), timeout=5) as s:
        s.sendall((op + "\n").encode("utf-8"))
        buf = b""
        while not buf.endswith(b"\n"):
            chunk = s.recv(65536)
            if not chunk:
                break
            buf += chunk
    return json.loads(buf.decode("utf-8", "replace"))


def main() -> int:
    save_path = Path(sys.argv[1]) if len(sys.argv) > 1 else None
    if save_path is None:
        rows = state_mod.list_saves()
        if not rows:
            print("no saves found")
            return 1
        save_path = Path(rows[0]["path"])

    live = ask("dump")
    if not live.get("ready"):
        print("mod says not ready — load a save first, then rerun")
        return 1

    disk = state_mod.load_state(save_path, include_items=False)

    pairs = [
        ("day", live["meta"]["day"], disk["meta"]["day"]),
        ("cash", live["money"]["cash"], disk["money"]["cash"]),
        ("wild_favor", live["money"]["wild_favor"], disk["money"]["wild_favor"]),
        ("rent_due_in", live["money"]["rent"]["due_in_days"], disk["money"]["rent"]["due_in_days"]),
        ("rent_amount", live["money"]["rent"]["amount"], disk["money"]["rent"]["amount"]),
        ("evidence", live["risk"]["evidence"], disk["risk"]["evidence"]),
        (
            "crime_now_total",
            sum(v for v in live["risk"]["crime_now"].values() if isinstance(v, int)),
            disk["risk"]["crime_now_total"],
        ),
    ]

    for key in sorted(live["risk"]["reputation"]):
        pairs.append(
            (f"rep:{key.replace('FACTION_', '')}",
             live["risk"]["reputation"][key],
             disk["risk"]["reputation"].get(key))
        )

    print(f"live  <- mod on {HOST}:{PORT}")
    print(f"disk  <- {save_path.name}\n")
    print(f"{'field':28s} {'live':>12s} {'save':>12s}   result")
    bad = 0
    for name, lv, dv in pairs:
        same = (lv == dv) or (
            isinstance(lv, float) and isinstance(dv, float) and abs(lv - dv) < 0.01
        )
        if not same:
            bad += 1
        print(f"{name:28s} {str(lv):>12s} {str(dv):>12s}   {'OK' if same else 'DIFF'}")

    print(f"\n{len(pairs) - bad}/{len(pairs)} match")
    return 0 if bad == 0 else 2


if __name__ == "__main__":
    raise SystemExit(main())
