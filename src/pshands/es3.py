"""Easy Save 3 (.es3) reader for Probably Stolen.

The game writes saves as *almost* JSON. Three deviations break a stock parser:

1. ``Dictionary<int, T>`` is written with bare numeric keys, including negative
   ones:  ``{"coords":{8376:{...},-103:{...}}}``
2. Some strings contain a backslash that is not a JSON escape sequence
   (Easy Save escapes some characters its own way).
3. Top-level values are wrapped as ``{"__type": "...", "value": ...}``.

``loads`` fixes 1 and 2 with a single character-level pass (so we never rewrite
text that happens to live inside a string literal), and ``unwrap`` collapses 3.
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

_ESCAPES = set('"\\/bfnrtu')


def quote_numeric_keys(text: str) -> str:
    """Quote bare integer object keys (``{12:`` / ``,-103:``) outside of strings."""
    out: list[str] = []
    i = 0
    n = len(text)
    in_string = False
    escaped = False
    while i < n:
        ch = text[i]
        if in_string:
            out.append(ch)
            if escaped:
                escaped = False
            elif ch == "\\":
                escaped = True
            elif ch == '"':
                in_string = False
            i += 1
            continue

        if ch == '"':
            in_string = True
            out.append(ch)
            i += 1
            continue

        if ch in "{,":
            j = i + 1
            if j < n and text[j] == "-":
                j += 1
            start = j
            while j < n and text[j].isdigit():
                j += 1
            if j > start and j < n and text[j] == ":":
                out.append(ch)
                out.append('"')
                out.append(text[i + 1 : j])
                out.append('"')
                i = j
                continue

        out.append(ch)
        i += 1
    return "".join(out)


def fix_stray_backslashes(text: str) -> str:
    """Double any backslash that is not the start of a valid JSON escape."""
    out: list[str] = []
    i = 0
    n = len(text)
    while i < n:
        ch = text[i]
        if ch == "\\":
            nxt = text[i + 1] if i + 1 < n else ""
            if nxt and nxt in _ESCAPES:
                if nxt == "u":
                    # \uXXXX needs four hex digits; if they are missing, keep it literal.
                    hexpart = text[i + 2 : i + 6]
                    if len(hexpart) == 4 and all(c in "0123456789abcdefABCDEF" for c in hexpart):
                        out.append(text[i : i + 6])
                        i += 6
                        continue
                    out.append("\\\\")
                    i += 1
                    continue
                out.append(text[i : i + 2])
                i += 2
                continue
            out.append("\\\\")
            i += 1
            continue
        out.append(ch)
        i += 1
    return "".join(out)


def loads(text: str) -> Any:
    """Parse Easy Save 3 JSON text into plain Python objects."""
    return json.loads(fix_stray_backslashes(quote_numeric_keys(text)))


def load(path: str | Path) -> Any:
    return loads(Path(path).read_text(encoding="utf-8"))


def unwrap(node: Any) -> Any:
    """Collapse Easy Save's ``{"__type": ..., "value": ...}`` wrappers."""
    if isinstance(node, dict):
        if len(node) == 2 and "__type" in node and "value" in node:
            return unwrap(node["value"])
        return {k: unwrap(v) for k, v in node.items()}
    if isinstance(node, list):
        return [unwrap(v) for v in node]
    return node


def load_unwrapped(path: str | Path) -> Any:
    return unwrap(load(path))
