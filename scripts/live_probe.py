"""Send raw ops to the in-game SpireHands bridge and print the FULL reply.

probe_mod.py pretty-prints only the first 1600 chars, which silently truncates
list_inventory / demand_scan on a real shop. This one never truncates and can
dump to a file for eyeballing.

    python scripts/live_probe.py status
    python scripts/live_probe.py list_inventory --out inv.json
    python scripts/live_probe.py act.place_for_sale 12345
    python scripts/live_probe.py "act.bargain SellRaise 25"

Dev tool. Not part of the MCP surface.
"""

import json
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src"))

from pshands.live import LiveClient, LiveUnavailable


def main() -> int:
    argv = sys.argv[1:]
    out_path = None
    if "--out" in argv:
        i = argv.index("--out")
        out_path = argv[i + 1]
        del argv[i:i + 2]

    if not argv:
        print(__doc__)
        return 2

    # "act.place_for_sale 12345" arrives as two argv entries; re-join them into one op.
    takes_args = ("act.", "call", "read", "ui")
    if len(argv) > 1 and argv[0].lower().startswith(takes_args):
        ops = [" ".join(argv)]
    else:
        ops = argv

    client = LiveClient()
    rc = 0
    for op in ops:
        try:
            data = client.ask(op)
        except LiveUnavailable as exc:
            print(f"{op}: cannot connect ({exc})")
            return 1

        ok = data.get("ok")
        err = data.get("error")
        print(f"=== {op}  ok={ok}" + (f"  error={err}" if err else ""))
        text = json.dumps(data, ensure_ascii=False, indent=1)
        if out_path:
            with open(out_path, "w", encoding="utf-8") as fh:
                fh.write(text)
            print(f"    -> {out_path} ({len(text)} chars)")
        else:
            print(text)
        if not ok:
            rc = 1
    return rc


if __name__ == "__main__":
    raise SystemExit(main())
