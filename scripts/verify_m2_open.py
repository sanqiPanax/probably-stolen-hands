"""M2.1 verification: can we open the shop through the real UI entry point?

Waits for the game + a loaded save, then:
    read StoreShutterButton.isClosed
    ui   StoreShutterButton OnClick
    read StoreShutterButton.isClosed
    status
"""

import json
import socket
import sys
import time

HOST, PORT = "127.0.0.1", 47311


def ask(op: str, timeout: float = 8.0) -> dict:
    with socket.create_connection((HOST, PORT), timeout=timeout) as s:
        s.sendall((op + "\n").encode("utf-8"))
        buf = b""
        while not buf.endswith(b"\n"):
            chunk = s.recv(65536)
            if not chunk:
                break
            buf += chunk
    return json.loads(buf.decode("utf-8", "replace"))


def wait_ready(deadline_sec: int = 180) -> dict:
    end = time.time() + deadline_sec
    last = None
    while time.time() < end:
        try:
            st = ask("status", timeout=10)
        except OSError:
            last = "no connection"
            time.sleep(2)
            continue
        if st.get("ok"):
            return st
        last = st.get("error")
        time.sleep(2)
    raise SystemExit(f"not ready after {deadline_sec}s: {last}")


def main() -> int:
    st = wait_ready()
    print(f"ready: day={st['day']} cash={st['cash']} client={st['client_arrived']}")

    before = ask("read StoreShutterButton.isClosed")
    print("door before :", before)

    clicked = ask("ui StoreShutterButton OnClick")
    print("click       :", clicked)
    time.sleep(2.0)

    after = ask("read StoreShutterButton.isClosed")
    print("door after  :", after)

    st2 = ask("status")
    print("status      :", json.dumps(st2, ensure_ascii=False))

    changed = before.get("value") != after.get("value")
    print("\nRESULT:", "door state changed" if changed else "door state unchanged (still closed/open?)")
    return 0 if changed else 3


if __name__ == "__main__":
    raise SystemExit(main())
