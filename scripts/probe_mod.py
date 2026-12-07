"""Talk to the in-game SpireHands bridge (mod).  Dev tool, not part of the MCP surface.

    python scripts/probe_mod.py            # ping + dump
    python scripts/probe_mod.py ping
    python scripts/probe_mod.py dump

The mod listens on 127.0.0.1:47311 and speaks a one-line protocol:
    ping  -> {"ok":true,...}
    dump  -> live state snapshot
"""

import json
import socket
import sys

HOST, PORT = "127.0.0.1", 47311


def ask(op: str) -> str:
    with socket.create_connection((HOST, PORT), timeout=5) as s:
        s.sendall((op + "\n").encode("utf-8"))
        buf = b""
        while not buf.endswith(b"\n"):
            chunk = s.recv(65536)
            if not chunk:
                break
            buf += chunk
    return buf.decode("utf-8", "replace").strip()


def main() -> int:
    argv = sys.argv[1:]
    takes_args = ("act.", "call", "read", "ui")
    if len(argv) > 1 and argv[0].lower().startswith(takes_args):
        ops = [" ".join(argv)]          # act.bargain SellRaise 25 / call BeginDay -> one line
    else:
        ops = argv or ["ping", "dump"]

    for op in ops:
        try:
            raw = ask(op)
        except OSError as exc:
            print(f"{op}: cannot connect ({exc}) — is the game running and the mod enabled?")
            return 1
        try:
            data = json.loads(raw)
            print(f"{op}: ok={data.get('ok')} ready={data.get('ready')}")
            print(json.dumps(data, ensure_ascii=False, indent=1)[:1600])
        except json.JSONDecodeError:
            print(f"{op}: {raw[:400]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
