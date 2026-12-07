"""Minimal MCP server (stdio, newline-delimited JSON-RPC 2.0) for Probably Stolen.

Read-only: every tool parses a save file. No game process is touched, no action is
sent. This is the "eyes" half of the hands project; the "hands" half needs a mod and
will come later (see docs/04-roadmap.md).

Run it:
    python -m pshands.mcp_server              # speak MCP on stdio
    python -m pshands.mcp_server --demo       # print the tool list + a sample report

Wire it into a client (example):
    {
      "mcpServers": {
        "pshands": {
          "command": "python",
          "args": ["-m", "pshands.mcp_server"],
          "env": {"PYTHONPATH": "F:/DoGame/ProbablyStolenHands/src"}
        }
      }
    }
"""

from __future__ import annotations

import json
import sys
import traceback
from pathlib import Path
from typing import Any

from . import live as live_mod
from . import state as state_mod

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stdin.reconfigure(encoding="utf-8", errors="replace")
except Exception:  # noqa: BLE001
    pass

SERVER_NAME = "pshands"
SERVER_VERSION = "0.1.0"
DEFAULT_PROTOCOL = "2024-11-05"

TOOLS: list[dict[str, Any]] = [
    {
        "name": "list_saves",
        "description": "List every Probably Stolen save on disk (slot, day, cash, mtime).",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "day_report",
        "description": (
            "One-page Chinese briefing for a save or for the live game: day, cash, rent due, "
            "evidence/crime, reputation, inventory totals and the most valuable items."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "save": {"type": "string", "description": "Save file path (default: newest)"},
                "source": {
                    "type": "string",
                    "enum": ["save", "live"],
                    "description": "save = read the file (default); live = ask the running game",
                },
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "read_state",
        "description": (
            "Canonical state as JSON: meta (day/difficulty/scenario/perks), money "
            "(cash/rent/loan), risk (evidence/crime/trackers/reputation), inventory summary."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "save": {"type": "string", "description": "Save file path (default: newest)"},
                "source": {
                    "type": "string",
                    "enum": ["save", "live"],
                    "description": "save = read the file (default); live = ask the running game",
                },
                "include_items": {
                    "type": "boolean",
                    "description": "Save source only: include every item stack (large). Default false.",
                },
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "live_status",
        "description": (
            "Is the game running with the SpireHands mod loaded? Returns ping details "
            "(store_loaded tells you whether a save is actually in memory)."
        ),
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "list_items",
        "description": "Item stacks from one inventory area (or all), sorted by total value.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "save": {"type": "string"},
                "area": {
                    "type": "string",
                    "description": "main / back / showcase / sold / documents / ... (omit for all)",
                },
                "min_unit_value": {"type": "integer", "description": "Drop cheaper stacks"},
                "limit": {"type": "integer", "description": "Default 30"},
            },
            "additionalProperties": False,
        },
    },
]


def _resolve(save: str | None) -> Path:
    if save:
        p = Path(save)
        if not p.exists():
            raise FileNotFoundError(f"save not found: {p}")
        return p
    rows = state_mod.list_saves()
    if not rows:
        raise FileNotFoundError(f"no saves under {state_mod.save_dir()}")
    return Path(rows[0]["path"])


def _tool_list_saves(_: dict) -> str:
    rows = state_mod.list_saves()
    if not rows:
        return f"no saves under {state_mod.save_dir()}"
    lines = ["name                                      day     cash  mtime"]
    for r in rows:
        lines.append(
            f"{r['name']:40s} {str(r.get('day')):>5} {str(r.get('cash')):>8}  {r['mtime']}"
        )
    return "\n".join(lines)


def _tool_day_report(args: dict) -> str:
    if (args.get("source") or "save") == "live":
        return state_mod.day_report(live_mod.LiveClient().dump())
    st = state_mod.load_state(_resolve(args.get("save")), include_items=True)
    return state_mod.day_report(st)


def _tool_read_state(args: dict) -> str:
    if (args.get("source") or "save") == "live":
        return json.dumps(live_mod.LiveClient().dump(), ensure_ascii=False, indent=1)
    st = state_mod.load_state(
        _resolve(args.get("save")), include_items=bool(args.get("include_items", False))
    )
    return json.dumps(st, ensure_ascii=False, indent=1)


def _tool_live_status(_: dict) -> str:
    client = live_mod.LiveClient()
    try:
        pong = client.ping()
    except live_mod.LiveUnavailable as exc:
        return f"offline: {exc}"
    return json.dumps(pong, ensure_ascii=False, indent=1) + (
        "\n(save loaded in memory)" if pong.get("store_loaded") else
        "\n(mod is up but no save is loaded — load one from the main menu)"
    )


def _tool_list_items(args: dict) -> str:
    st = state_mod.load_state(_resolve(args.get("save")), include_items=True)
    area = args.get("area")
    min_value = int(args.get("min_unit_value") or 0)
    limit = int(args.get("limit") or 30)

    inv = st.get("inventory") or {}
    pool = inv.get(area, []) if area else [i for items in inv.values() for i in items]
    pool = [i for i in pool if (i.get("unit_value") or 0) >= min_value]
    pool.sort(key=lambda i: i["total_value"], reverse=True)

    if not pool:
        return f"no items (area={area or 'all'}, min_unit_value={min_value})"
    lines = ["area      name                            x / unit / total   tags"]
    for it in pool[:limit]:
        tags = ",".join(t for t in it["tags"] if t.isupper())[:42]
        lines.append(
            f"{it['area']:9s} {str(it['name'])[:30]:30s} "
            f"{it['count']:>3} {it['unit_value']:>7} {it['total_value']:>8}   {tags}"
        )
    return "\n".join(lines)


HANDLERS = {
    "list_saves": _tool_list_saves,
    "day_report": _tool_day_report,
    "read_state": _tool_read_state,
    "list_items": _tool_list_items,
    "live_status": _tool_live_status,
}


def _reply(msg_id: Any, result: dict) -> None:
    _write({"jsonrpc": "2.0", "id": msg_id, "result": result})


def _error(msg_id: Any, code: int, message: str, data: str | None = None) -> None:
    err: dict[str, Any] = {"code": code, "message": message}
    if data:
        err["data"] = data
    _write({"jsonrpc": "2.0", "id": msg_id, "error": err})


def _write(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def handle(msg: dict) -> None:
    method = msg.get("method")
    msg_id = msg.get("id")

    if method == "initialize":
        requested = (msg.get("params") or {}).get("protocolVersion") or DEFAULT_PROTOCOL
        _reply(
            msg_id,
            {
                "protocolVersion": requested,
                "capabilities": {"tools": {"listChanged": False}},
                "serverInfo": {"name": SERVER_NAME, "version": SERVER_VERSION},
            },
        )
        return

    if method in ("notifications/initialized", "initialized"):
        return  # notification, no response

    if method == "ping":
        _reply(msg_id, {})
        return

    if method == "tools/list":
        _reply(msg_id, {"tools": TOOLS})
        return

    if method == "tools/call":
        params = msg.get("params") or {}
        name = params.get("name")
        args = params.get("arguments") or {}
        fn = HANDLERS.get(name)
        if fn is None:
            _error(msg_id, -32602, f"unknown tool: {name}")
            return
        try:
            text = fn(args)
            _reply(msg_id, {"content": [{"type": "text", "text": text}], "isError": False})
        except Exception as exc:  # noqa: BLE001
            _reply(
                msg_id,
                {
                    "content": [
                        {"type": "text", "text": f"{type(exc).__name__}: {exc}"}
                    ],
                    "isError": True,
                },
            )
        return

    if msg_id is not None:
        _error(msg_id, -32601, f"method not found: {method}")


def serve() -> int:
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError as exc:
            _error(None, -32700, f"parse error: {exc}")
            continue
        try:
            handle(msg)
        except Exception:  # noqa: BLE001 - never die mid-session
            _error(msg.get("id"), -32603, "internal error", traceback.format_exc(limit=3))
    return 0


def demo() -> int:
    print(f"{SERVER_NAME} v{SERVER_VERSION} — read-only save reader")
    print(f"saves directory: {state_mod.save_dir()}")
    print(f"\ntools ({len(TOOLS)}):")
    for t in TOOLS:
        print(f"  - {t['name']}: {t['description'].splitlines()[0]}")
    saves = state_mod.list_saves()
    if not saves:
        print("\n(no saves found, nothing to show)")
        return 1
    print(f"\n--- day_report({saves[0]['name']}) ---")
    print(_tool_day_report({"save": saves[0]["path"]}))
    return 0


def main(argv: list[str] | None = None) -> int:
    argv = argv if argv is not None else sys.argv[1:]
    if argv and argv[0] in ("--demo", "-d"):
        return demo()
    if argv and argv[0] in ("--help", "-h"):
        print(__doc__)
        return 0
    return serve()


if __name__ == "__main__":
    raise SystemExit(main())
