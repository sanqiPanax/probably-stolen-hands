"""Full trade attempt: inventory -> demand -> place on counter -> sell -> verify cash.

Prints a compact summary at each hop so the first broken link is obvious.
"""

import json
import socket
import sys
import time

HOST, PORT = "127.0.0.1", 47311


def ask(op: str, t: float = 15.0, tries: int = 4) -> dict:
    last = None
    for _ in range(tries):
        try:
            with socket.create_connection((HOST, PORT), timeout=t) as s:
                s.sendall((op + "\n").encode("utf-8"))
                buf = b""
                while not buf.endswith(b"\n"):
                    chunk = s.recv(65536)
                    if not chunk:
                        break
                    buf += chunk
            return json.loads(buf.decode("utf-8", "replace"))
        except (OSError, json.JSONDecodeError) as exc:
            last = exc
            time.sleep(2)
    return {"ok": False, "error": f"transport: {last}"}


def main() -> int:
    end = time.time() + 180
    while time.time() < end:
        st = ask("status")
        if st.get("ok"):
            break
        time.sleep(2)
    else:
        raise SystemExit("not ready")

    print(f"day={st['day']} cash={st['cash']} client={st['client_arrived']}")

    door = ask("read StoreShutterButton.isClosed")
    if str(door.get("value")).lower() == "true":
        print("opening shop:", ask("ui StoreShutterButton OnClick").get("ok"))
        time.sleep(3)

    st = ask("status")
    if not st.get("client_arrived"):
        print("call_next:", ask("act.call_next").get("ok"))
        time.sleep(3)

    for _ in range(3):
        r = ask("act.advance_dialog")
        if not r.get("advanced"):
            break
        time.sleep(1)

    inv = ask("list_inventory")
    print(f"\ninventory areas: {inv.get('total_items')} items")
    for a in inv.get("areas", [])[:6]:
        names = ", ".join(str(i.get("name"))[:12] for i in a["items"][:4])
        print(f"  {a['area']:22s} {a['count']:>3}  {names}")

    scan = ask("demand_scan")
    wanted = scan.get("wanted", [])
    print(f"\ndemand_scan: scanned={scan.get('scanned')} wanted={len(wanted)}")
    for w in wanted[:8]:
        print(f"  #{w['unique_id']:<6} {str(w['name'])[:20]:22s} value={w['value']:>5} area={w['area']}")

    if not wanted:
        print("\nno wanted items — cannot place anything")
        return 4

    target = wanted[0]
    print(f"\nplacing #{target['unique_id']} {target['name']}")
    print("  ", ask(f"act.place_for_sale {target['unique_id']}"))

    st = ask("status")
    print(f"can_sell_from_table = {st.get('can_sell_from_table')}")

    before = ask("dump").get("money", {}).get("cash")
    if st.get("can_sell_from_table"):
        print("sell_all:", ask("act.sell_all"))
        time.sleep(2)
    after = ask("dump").get("money", {}).get("cash")
    print(f"\ncash: {before} -> {after}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
