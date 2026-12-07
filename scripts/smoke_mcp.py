"""Drive the MCP server over stdin/stdout exactly like a real client would."""
import json
import os
import subprocess
import sys
from pathlib import Path

SRC = Path(__file__).resolve().parents[1] / "src"

requests = [
    {"jsonrpc": "2.0", "id": 1, "method": "initialize",
     "params": {"protocolVersion": "2024-11-05", "capabilities": {},
                "clientInfo": {"name": "smoke", "version": "0"}}},
    {"jsonrpc": "2.0", "method": "notifications/initialized"},
    {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
    {"jsonrpc": "2.0", "id": 3, "method": "tools/call",
     "params": {"name": "list_saves", "arguments": {}}},
    {"jsonrpc": "2.0", "id": 4, "method": "tools/call",
     "params": {"name": "day_report", "arguments": {}}},
    {"jsonrpc": "2.0", "id": 5, "method": "tools/call",
     "params": {"name": "list_items", "arguments": {"area": "showcase", "limit": 5}}},
    {"jsonrpc": "2.0", "id": 6, "method": "tools/call",
     "params": {"name": "read_state", "arguments": {"include_items": False}}},
    {"jsonrpc": "2.0", "id": 7, "method": "tools/call",
     "params": {"name": "live_status", "arguments": {}}},
    {"jsonrpc": "2.0", "id": 8, "method": "tools/call",
     "params": {"name": "read_state", "arguments": {"source": "live"}}},
]

payload = "\n".join(json.dumps(r, ensure_ascii=False) for r in requests) + "\n"

env = dict(os.environ)
env["PYTHONPATH"] = str(SRC)
env["PYTHONIOENCODING"] = "utf-8"

proc = subprocess.run(
    [sys.executable, "-m", "pshands.mcp_server"],
    input=payload.encode("utf-8"),
    capture_output=True,
    env=env,
)

print("returncode:", proc.returncode)
if proc.stderr:
    print("stderr:", proc.stderr.decode("utf-8", "replace")[:800])

for line in proc.stdout.decode("utf-8", "replace").splitlines():
    if not line.strip():
        continue
    msg = json.loads(line)
    mid = msg.get("id")
    if "error" in msg:
        print(f"[{mid}] ERROR {msg['error']}")
        continue
    result = msg.get("result", {})
    if "tools" in result:
        print(f"[{mid}] tools: {[t['name'] for t in result['tools']]}")
    elif "content" in result:
        text = result["content"][0]["text"]
        print(f"[{mid}] isError={result.get('isError')}")
        print("      " + text.replace("\n", "\n      ")[:700])
    else:
        print(f"[{mid}] {json.dumps(result, ensure_ascii=False)[:200]}")
