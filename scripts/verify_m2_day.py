"""M2.2: walk a full day cycle through the real UI entry points.

    door state -> open shutter -> close shutter -> bedroll -> end-of-day UI -> confirm

Prints every step so a failure points at the exact hop that broke.
"""

import json
import socket
import sys
import time

HOST, PORT = "127.0.0.1", 47311


def ask(op: str, timeout: float = 10.0, retries: int = 4) -> dict:
    last = None
    for _ in range(retries):
        try:
            with socket.create_connection((HOST, PORT), timeout=timeout) as s:
                s.sendall((op + "\n").encode("utf-8"))
                buf = b""
                while not buf.endswith(b"\n"):
                    chunk = s.recv(65536)
                    if not chunk:
                        break
                    buf += chunk
            return json.loads(buf.decode("utf-8", "replace"))
        except (OSError, json.JSONDecodeError) as exc:  # "main thread busy" is common while loading
            last = exc
            time.sleep(2)
    raise SystemExit(f"{op}: {last}")


def show(label: str, value) -> None:
    print(f"{label:26s} {json.dumps(value, ensure_ascii=False)}")


def ready(deadline: int = 180) -> dict:
    end = time.time() + deadline
    while time.time() < end:
        st = ask("status")
        if st.get("ok"):
            return st
        time.sleep(2)
    raise SystemExit("game/mod not ready (load a save first)")


def main() -> int:
    st = ready()
    print(f"start: day={st['day']} cash={st['cash']}\n")

    show("door (isClosed)", ask("read StoreShutterButton.isClosed"))
    show("click shutter", ask("ui StoreShutterButton OnClick"))
    time.sleep(2.5)
    show("door (isClosed)", ask("read StoreShutterButton.isClosed"))

    show("click bedroll", ask("ui StoreBedroll OnClick"))
    time.sleep(2.0)
    show("endofday isOpen", ask("read EndOfDayUIManager.IsOpen"))

    show("confirm end day", ask("ui EndOfDayUIManager OnEndDayButtonClick"))
    time.sleep(4.0)

    st2 = ask("status")
    show("status after", st2)
    print("\nRESULT:", "day advanced" if st2.get("day") != st.get("day") else "day unchanged")
    return 0 if st2.get("day") != st.get("day") else 3


if __name__ == "__main__":
    raise SystemExit(main())
