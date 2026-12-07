"""Wait for a customer: open the shutter if needed, then poll until someone is at the counter."""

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


def main() -> int:
    deadline = time.time() + float(sys.argv[1] if len(sys.argv) > 1 else 240)
    opened = False
    last_report = 0.0

    while time.time() < deadline:
        door = ask("read StoreShutterButton.isClosed")
        is_closed = str(door.get("value")).lower() == "true"
        if is_closed and not opened:
            print("shutter closed -> opening")
            print("  ", ask("ui StoreShutterButton OnClick"))
            opened = True
            time.sleep(3)
            continue

        st = ask("status")
        if st.get("ok") and st.get("client_arrived"):
            print(f"CUSTOMER ARRIVED  day={st['day']} cash={st['cash']}")
            return 0

        if time.time() - last_report > 15:
            print(f"waiting... door_closed={is_closed} day={st.get('day')} cash={st.get('cash')}")
            last_report = time.time()
        time.sleep(4)

    print("timed out waiting for a customer")
    return 5


if __name__ == "__main__":
    raise SystemExit(main())
