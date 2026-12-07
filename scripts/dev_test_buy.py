"""Dev helper: find a customer who is *selling* something and buy from them once.

Answers three questions in one shot (2026-12-07):
  1. does ``act.buy_client_offer`` actually move money and goods,
  2. does the auto-store path land the item in the main inventory (``stored: true``),
  3. does the ``CanAccept`` guard fire ("does not fit") on a full grid.

    python scripts/dev_test_buy.py [--tries 8] [--wait 5]

Dev tool. Not part of the MCP surface.
"""

import argparse
import json
import os
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src"))

from pshands.live import LiveClient


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--tries", type=int, default=8)
    ap.add_argument("--wait", type=float, default=5.0)
    args = ap.parse_args()

    live = LiveClient()

    if live.ask("status").get("shutter_closed"):
        live.ask("act.toggle_shutter")
        time.sleep(2)

    for i in range(args.tries):
        dump = live.ask("dump")
        client = (dump.get("client") or {})
        status = live.ask("status")
        print(f"[{i}] {client.get('display_name') or '<none>'} "
              f"arrived={client.get('arrived')} "
              f"can_buy={status.get('can_buy_from_table')} "
              f"back_items={status.get('back_items')}")

        if client.get("arrived") and status.get("can_buy_from_table"):
            before = status.get("cash")
            reply = live.ask("act.buy_client_offer")
            after = live.ask("status").get("cash")
            print(f"    buy -> ok={reply.get('ok')} bought={reply.get('bought')} "
                  f"spent={reply.get('cash_spent')} cash {before} -> {after} "
                  f"(actual delta {(after or 0) - (before or 0)})")
            for item in reply.get("items") or []:
                print("      " + json.dumps(item, ensure_ascii=False))
            return 0 if reply.get("ok") else 1

        if i == args.tries - 1:
            break
        live.ask("act.dismiss_client 1")
        time.sleep(1.5)
        live.ask("act.call_next")
        time.sleep(args.wait)

    print("no selling customer found")
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
