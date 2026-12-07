"""Live channel: talks to the SpireHands mod inside the running game.

The mod listens on 127.0.0.1:47311 and speaks a one-line protocol
(``ping`` / ``dump``). This module turns that into plain Python dicts so the
rest of the package can treat "live memory" and "save file" as two sources of
the same schema.

Read-only: nothing here sends an action.
"""

from __future__ import annotations

import json
import socket
from typing import Any

DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 47311
DEFAULT_TIMEOUT = 5.0


class LiveUnavailable(RuntimeError):
    """The game is not running, or the mod is not enabled/loaded."""


class LiveClient:
    def __init__(self, host: str = DEFAULT_HOST, port: int = DEFAULT_PORT, timeout: float = DEFAULT_TIMEOUT):
        self.host = host
        self.port = port
        self.timeout = timeout

    def ask(self, op: str) -> dict[str, Any]:
        try:
            with socket.create_connection((self.host, self.port), timeout=self.timeout) as sock:
                sock.sendall((op + "\n").encode("utf-8"))
                buf = b""
                while not buf.endswith(b"\n"):
                    chunk = sock.recv(65536)
                    if not chunk:
                        break
                    buf += chunk
        except OSError as exc:
            raise LiveUnavailable(
                f"cannot reach the game on {self.host}:{self.port} ({exc}). "
                "Start the game and enable the SpireHands mod."
            ) from exc

        text = buf.decode("utf-8", "replace").strip()
        if not text:
            raise LiveUnavailable("empty reply from the mod")
        try:
            return json.loads(text)
        except json.JSONDecodeError as exc:
            raise LiveUnavailable(f"bad reply from the mod: {text[:200]}") from exc

    def ping(self) -> dict[str, Any]:
        return self.ask("ping")

    def dump(self) -> dict[str, Any]:
        data = self.ask("dump")
        if not data.get("ready"):
            raise LiveUnavailable("mod is up but no save is loaded (PlayerStore.instance is null)")
        return data

    def available(self) -> bool:
        try:
            return bool(self.ping().get("ok"))
        except LiveUnavailable:
            return False
