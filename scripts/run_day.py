"""Run one or more full game days with a scripted policy (no LLM).

    python scripts/run_day.py                 # serve today only
    python scripts/run_day.py --days 2        # serve + end day, twice
    python scripts/run_day.py --markup 25     # ask for +25% on every sale
    python scripts/run_day.py --no-markup     # sell at list price

Used as the M3 smoke test from docs/09 §8 Step 2: if this cannot survive three days in a row
without manual help, nothing above it is worth building.
"""

import argparse
import json
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src"))

from pshands.live import LiveClient, LiveUnavailable
from pshands.orchestrator import Orchestrator


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--days", type=int, default=1)
    ap.add_argument("--markup", type=int, default=10)
    ap.add_argument("--no-markup", action="store_true")
    ap.add_argument("--max-clients", type=int, default=20)
    ap.add_argument("--report", default=None, help="write the per-day summary to this JSON file")
    args = ap.parse_args()

    orchestrator = Orchestrator(LiveClient(), log=print)
    try:
        if not orchestrator.live.ping().get("store_loaded"):
            print("存档还没载入（store_loaded=false）")
            return 2
    except LiveUnavailable as exc:
        print(f"连不上游戏：{exc}")
        return 2

    markup = None if args.no_markup else args.markup
    report = []

    for i in range(args.days):
        day = orchestrator.dump().get("meta", {}).get("day")
        print(f"\n=== 第 {day} 天 开始（现金 {orchestrator.status().get('cash')}）")
        result = orchestrator.run_day(markup=markup, max_clients=args.max_clients)
        result["day"] = day
        report.append(result)
        print(f"--- 第 {day} 天 收工：服务 {result['served']} 人，成交 {result['sold']} 单，"
              f"现金 {result['cash_start']} -> {result['cash_end']}（{result['delta']:+d}）")

        if i < args.days - 1:
            ended = orchestrator.end_day()
            print(f"--- 过夜：第 {ended['day_before']} 天 -> 第 {ended['day_after']} 天 "
                  f"({'成功' if ended['ok'] else '失败'})")
            if not ended["ok"]:
                break

    if args.report:
        with open(args.report, "w", encoding="utf-8") as handle:
            json.dump(report, handle, ensure_ascii=False, indent=2)
        print(f"\n报告 -> {os.path.abspath(args.report)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
