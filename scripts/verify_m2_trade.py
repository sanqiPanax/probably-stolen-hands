"""M2 trade probe: advance the customer dialog, then try to buy from the counter.

Steps print individually so a failure points at the exact hop.
"""

import json
import socket
import sys
import time

HOST, PORT = "127.0.0.1", 47311


def ask(op: str, t: float = 12.0, tries: int = 4) -> dict:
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


def show(label: str, r) -> None:
    print(f"{label:26s} {json.dumps(r, ensure_ascii=False)}")


def ready(deadline: int = 180) -> dict:
    end = time.time() + deadline
    while time.time() < end:
        st = ask("status")
        if st.get("ok"):
            return st
        time.sleep(2)
    raise SystemExit("not ready: load a save in game first")


def main() -> int:
    st = ready()
    print(f"start: day={st['day']} cash={st['cash']} client={st['client_arrived']}")

    if not st.get("client_arrived"):
        print("no customer at the counter — open the shop and wait for one")
        return 4

    show("advance dialog", ask("act.advance_dialog"))
    time.sleep(1.5)
    st = ask("status")
    print(f"after advance: can_buy={st.get('can_buy_from_table')} can_sell={st.get('can_sell_from_table')}")

    if st.get("can_buy_from_table"):
        show("buy_all", ask("act.buy_all"))
        time.sleep(1.0)
    if st.get("can_sell_from_table"):
        show("sell_all", ask("act.sell_all"))
        time.sleep(1.0)

    show("status", ask("status"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
