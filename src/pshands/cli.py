"""Small command line front end — handy for eyeballing a save without an MCP client.

    python -m pshands.cli saves                 # list every save on disk
    python -m pshands.cli report                # newest save -> 日报
    python -m pshands.cli state --json          # canonical state as JSON
    python -m pshands.cli state --items         # include full inventory
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

from . import state as state_mod

# Windows consoles default to the ANSI code page; the save text is UTF-8.
try:  # pragma: no cover - environment dependent
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:  # noqa: BLE001
    pass


def _resolve(arg: str | None) -> Path:
    if arg:
        return Path(arg)
    saves = state_mod.list_saves()
    if not saves:
        sys.exit(f"no saves found under {state_mod.save_dir()}")
    return Path(saves[0]["path"])


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(prog="pshands", description="Probably Stolen save reader")
    sub = ap.add_subparsers(dest="cmd", required=True)

    sub.add_parser("saves", help="list saves")

    p_report = sub.add_parser("report", help="human readable day report")
    p_report.add_argument("--save", help="save file (default: newest)")

    p_state = sub.add_parser("state", help="canonical state")
    p_state.add_argument("--save", help="save file (default: newest)")
    p_state.add_argument("--json", action="store_true", help="compact JSON")
    p_state.add_argument("--items", action="store_true", help="include every item stack")

    args = ap.parse_args(argv)

    if args.cmd == "saves":
        rows = state_mod.list_saves()
        if not rows:
            print(f"no saves under {state_mod.save_dir()}")
            return 1
        for r in rows:
            print(f"{r['name']:42s} day={str(r.get('day')):>5}  cash={str(r.get('cash')):>8}  {r['mtime']}")
        return 0

    path = _resolve(args.save)

    if args.cmd == "report":
        st = state_mod.load_state(path, include_items=True)
        print(state_mod.day_report(st))
        return 0

    st = state_mod.load_state(path, include_items=args.items)
    if args.json:
        print(json.dumps(st, ensure_ascii=False, indent=1))
    else:
        print(json.dumps({k: st[k] for k in ("save", "meta", "money", "risk", "inventory_summary")},
                         ensure_ascii=False, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
