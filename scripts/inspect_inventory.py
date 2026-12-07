"""Inventory discovery: dump areas, then ask which items the current customer wants."""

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
    print(f"day={st['day']} cash={st['cash']} client={st['client_arrived']}\n")

    dbg = ask("debug_inv")
    print("emporium:", dbg.get("emporium"))
    for a in dbg.get("areas", []):
        print(f"  {str(a['property']):24s} ident={str(a['identifier']):22s} items={a['items']}")

    inv = ask("list_inventory")
    print(f"\ntotal items: {inv.get('total_items')} in {inv.get('area_count')} areas")
    for a in (inv.get("areas") or [])[:5]:
        print(f"  {a['area']:24s} {a['count']:>3}  " +
              ", ".join(str(i.get('name'))[:14] for i in a["items"][:5]))

    if st.get("client_arrived"):
        scan = ask("demand_scan")
        print(f"\ndemand_scan: scanned={scan.get('scanned')} wanted={len(scan.get('wanted') or [])}")
        for w in (scan.get("wanted") or [])[:10]:
            print(f"  #{w['unique_id']:<6} {str(w['name'])[:22]:24s} value={w['value']:>5} area={w['area']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
