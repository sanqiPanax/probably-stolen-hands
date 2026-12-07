"""M2 trade loop: open -> call next -> advance dialog -> buy/sell -> dismiss (and call next).

Every step prints its raw reply, so the first failing hop is obvious.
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
    print(f"{label:28s} {json.dumps(r, ensure_ascii=False)[:300]}")


def main() -> int:
    end = time.time() + 180
    st = {}
    while time.time() < end:
        st = ask("status")
        if st.get("ok"):
            break
        time.sleep(2)
    if not st.get("ok"):
        raise SystemExit("not ready (load a save)")
    print(f"start: day={st['day']} cash={st['cash']} client={st['client_arrived']}\n")

    door = ask("read StoreShutterButton.isClosed")
    if str(door.get("value")).lower() == "true":
        show("open shutter", ask("ui StoreShutterButton OnClick"))
        time.sleep(3)

    if not ask("status").get("client_arrived"):
        show("call_next", ask("act.call_next"))
        time.sleep(3)

    st = ask("status")
    print(f"client_arrived = {st.get('client_arrived')}\n")
    if not st.get("client_arrived"):
        print("no customer yet — queue empty or still walking in")
        return 4

    for i in range(3):
        r = ask("act.advance_dialog")
        show(f"advance_dialog #{i + 1}", r)
        time.sleep(1.2)
        if not r.get("advanced"):
            break

    st = ask("status")
    print(f"can_buy={st.get('can_buy_from_table')} can_sell={st.get('can_sell_from_table')}\n")

    before = ask("dump").get("money", {}).get("cash")
    if st.get("can_buy_from_table"):
        show("buy_all", ask("act.buy_all"))
        time.sleep(1.5)
    if st.get("can_sell_from_table"):
        show("sell_all", ask("act.sell_all"))
        time.sleep(1.5)

    after = ask("dump").get("money", {}).get("cash")
    print(f"\ncash: {before} -> {after}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
