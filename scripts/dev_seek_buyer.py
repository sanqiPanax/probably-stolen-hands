"""Dev helper: cycle customers until one of them can actually buy from the counter.

The demand scan answers "would this client buy it if money were no object"
(``CanSellThisItem(item, ignoreBudget: true)``). Whether a sale can happen *now* is
``CanSellItemFromTable(false)``, which also checks the client's budget and phase — a
supplier who came to sell you goods will answer False no matter what you put out.

    python scripts/dev_seek_buyer.py [--tries 5] [--wait 5]

For each client: read demand, put the cheapest wanted item on the counter, ask the game
whether a sale is possible, undo the placement and move on if not.
Dev tool. Not part of the MCP surface.
"""

import argparse
import os
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src"))

from pshands.live import LiveClient


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--tries", type=int, default=5)
    ap.add_argument("--wait", type=float, default=5.0)
    args = ap.parse_args()

    live = LiveClient()

    for i in range(args.tries):
        dump = live.ask("dump")
        client = dump.get("client") or {}
        name = client.get("display_name") or "<none>"
        print(f"[{i}] {name} ({client.get('faction')}) arrived={client.get('arrived')}")

        demand = live.ask("demand_scan")
        wanted = sorted(demand.get("wanted") or [], key=lambda x: x.get("value") or 0)
        print(f"    demand={len(wanted)}" + (
            f" cheapest={wanted[0]['name']} ({wanted[0]['value']})" if wanted else ""))

        if wanted:
            uid = wanted[0]["unique_id"]
            live.ask(f"act.place_for_sale {uid}")
            time.sleep(1.0)
            status = live.ask("status")
            print(f"    after placing {wanted[0]['name']}: "
                  f"counter={status.get('counter_items')} can_sell={status.get('can_sell_from_table')} "
                  f"can_buy={status.get('can_buy_from_table')}")
            if status.get("can_sell_from_table"):
                print(f"SELLABLE: {wanted[0]['name']} uid={uid} on counter")
                return 0
            live.ask(f"act.remove_from_table {uid}")

        if i == args.tries - 1:
            break
        live.ask("act.dismiss_client 1")
        time.sleep(1.5)
        live.ask("act.call_next")
        time.sleep(args.wait)

    print("no selling client found")
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
