"""Layer 3 orchestration: turn atomic mod ops into one human-sized decision.

The mod (Layer 2) only knows how to move a single item or flip a single flag. Everything that
looks like "serve this customer" lives here, because Python is cheap to iterate and the C# side
costs a rebuild + game restart per change.

Hard constraints learned the hard way (see docs/08 §3 and docs/09 §4.7):

* goods for sale go to the **back counter** (``backInvinv``) — the front counter leaves every
  downstream ``Can*`` check false;
* after moving, ``PlacedItemForSelling`` must run so ``currentNegociatedItem`` points at the item;
* ``act.sell_all`` sells **everything** currently on the back counter, so the table is cleared
  before each customer;
* ``act.dismiss_client 1`` does not summon the next customer — call ``act.call_next`` again.

No strategy here: which item to sell, at what markup, is the caller's decision.
"""

from __future__ import annotations

import time
from typing import Any, Callable, Iterable

from .live import LiveClient, LiveUnavailable

BACK_COUNTER_NAMES = ("backInv", "backInvinv", "backInvinvElement")


class Orchestrator:
    def __init__(self, live: LiveClient | None = None, log: Callable[[str], None] | None = None):
        self.live = live or LiveClient()
        self._log = log or (lambda _msg: None)

    # ------------------------------------------------------------------ plumbing

    def log(self, msg: str) -> None:
        self._log(msg)

    def status(self) -> dict[str, Any]:
        return self.live.ask("status")

    def dump(self) -> dict[str, Any]:
        return self.live.ask("dump")

    def act(self, op: str, quiet: bool = False) -> dict[str, Any]:
        reply = self.live.ask(op)
        if not reply.get("ok") and not quiet:
            self.log(f"  ! {op} -> {reply.get('error')}")
        return reply

    def wait_until(self, predicate: Callable[[], bool], timeout: float = 8.0, interval: float = 0.4) -> bool:
        deadline = time.time() + timeout
        while time.time() < deadline:
            try:
                if predicate():
                    return True
            except LiveUnavailable:
                pass
            time.sleep(interval)
        return False

    # ------------------------------------------------------------------ shop door

    def ensure_open(self) -> dict[str, Any]:
        if self.status().get("shutter_closed"):
            self.act("act.toggle_shutter")
            self.wait_until(lambda: not self.status().get("shutter_closed"), timeout=6)
        return self.status()

    def ensure_closed(self) -> dict[str, Any]:
        if not self.status().get("shutter_closed"):
            self.act("act.close_shop")
            if not self.wait_until(lambda: self.status().get("shutter_closed"), timeout=4):
                # fallback: the close confirmation bubble (index 0 is the "yes" as laid out)
                self.act("act.choose 0")
                self.wait_until(lambda: self.status().get("shutter_closed"), timeout=4)
        return self.status()

    # ------------------------------------------------------------------ customers

    def call_next(self, wait_arrival: float = 6.0) -> bool:
        self.act("act.call_next")
        return self.wait_until(
            lambda: bool(self.dump().get("client", {}).get("arrived")), timeout=wait_arrival
        )

    def drain_dialog(self, max_rounds: int = 12) -> int:
        """Click through speech bubbles until the game reports nothing left to advance.

        "no clickable dialog bubble in scene" is the normal terminal state, not an error, so it
        is silenced — otherwise every single customer logs a scary line.
        """
        rounds = 0
        for _ in range(max_rounds):
            reply = self.act("act.advance_dialog", quiet=True)
            if not reply.get("advanced"):
                break
            rounds += 1
        return rounds

    def demand(self) -> dict[str, Any]:
        return self.live.ask("demand_scan")

    def back_counter_items(self) -> list[dict[str, Any]]:
        for area in self.live.ask("list_inventory").get("areas", []):
            if area.get("area") in BACK_COUNTER_NAMES:
                return area.get("items") or []
        return []

    def clear_table(self) -> int:
        """Empty the negotiation table so ``sell_all`` cannot sell something unintended."""
        cleared = 0
        for item in self.back_counter_items():
            if self.act(f"act.remove_from_table {item['unique_id']}").get("ok"):
                cleared += 1
        return cleared

    # ------------------------------------------------------------------ trade

    def sell(self, item_ids: Iterable[int], bargain: tuple[str, int] | None = ("Markup", 10)) -> dict[str, Any]:
        """Put the given items on the back counter, optionally bargain, then sell the table."""
        self.clear_table()
        for uid in item_ids:
            self.act(f"act.place_for_sale {uid}")

        state = self.status()
        if not state.get("can_sell_from_table"):
            return {
                "ok": False,
                "error": "can_sell_from_table is false",
                "negotiated": state.get("negotiated_item"),
                "status": state,
            }

        if bargain:
            self.act(f"act.bargain {bargain[0]} {bargain[1]}")

        before = state.get("cash")
        reply = self.act("act.sell_all")
        after = self.status().get("cash")
        return {
            "ok": bool(reply.get("ok")),
            "cash_before": before,
            "cash_after": after,
            "delta": (after or 0) - (before or 0),
        }

    def buy_client_offer(self) -> dict[str, Any]:
        """Buy whatever the customer is offering.

        The mod checks ``GraphUtils.CanAccept`` before spending money and stores each purchase
        itself, so a full inventory shows up as ``error: does not fit`` instead of "paid, goods
        still on the table".
        """
        return self.live.ask("act.buy_client_offer")

    def serve_client(self, markup: int | None = 10, buy: bool = True) -> dict[str, Any]:
        """One customer: buy their offer -> drain dialog -> ask what they want -> sell -> let go."""
        client = self.dump().get("client", {})
        if not client.get("arrived"):
            return {"outcome": "no_client"}

        bought = None
        if buy and self.status().get("can_buy_from_table"):
            reply = self.buy_client_offer()
            if reply.get("bought"):
                bought = {
                    "count": reply.get("bought"),
                    "spent": reply.get("cash_spent"),
                    "items": [i.get("name") for i in reply.get("items", []) if i.get("stored")],
                    "failed": [i for i in reply.get("items", []) if i.get("error")],
                }
                self.log(f"  买入 {bought['items']}  -{bought['spent']}")

        self.drain_dialog()
        wanted = self.demand().get("wanted") or []
        if not wanted:
            return {"outcome": "no_demand", "client": client.get("display_name"), "bought": bought}

        wanted.sort(key=lambda w: w.get("value") or 0, reverse=True)
        ids = [w["unique_id"] for w in wanted[:3]]
        result = self.sell(ids, ("Markup", markup) if markup else None)
        return {
            "outcome": "sold" if result.get("ok") else "sell_failed",
            "client": client.get("display_name"),
            "items": [w.get("name") for w in wanted[:3]],
            "bought": bought,
            **result,
        }

    # ------------------------------------------------------------------ day

    def run_day(self, markup: int | None = 10, max_clients: int = 20, max_idle: int = 5,
                buy: bool = True) -> dict[str, Any]:
        """Serve customers until nobody wants anything, then close the shop. Does NOT end the day.

        ``max_idle`` stops the loop after that many consecutive customers with no matching demand:
        a fully stocked shop can pull dozens of browsers in a row and walking all of them is pure
        waste (16 dead customers in the 2026-12-07 run).
        """
        self.ensure_open()
        start_cash = self.status().get("cash")
        served = sold = bought_total = 0
        idle = 0
        log: list[dict[str, Any]] = []

        for _ in range(max_clients):
            if not self.call_next():
                self.log("  没有顾客了，收工")
                break
            served += 1
            result = self.serve_client(markup, buy=buy)
            log.append(result)
            if result.get("bought"):
                bought_total += result["bought"]["count"] or 0
            if result["outcome"] == "sold":
                sold += 1
                idle = 0
                self.log(f"  卖出 {result.get('items')}  +{result.get('delta')}")
            else:
                idle += 1
                self.log(f"  {result['outcome']} {result.get('client') or ''}")
            self.act("act.dismiss_client 1")
            time.sleep(0.8)
            if idle >= max_idle:
                self.log(f"  连续 {idle} 位顾客没需求，收工")
                break

        closed = self.ensure_closed()
        return {
            "served": served,
            "sold": sold,
            "bought": bought_total,
            "cash_start": start_cash,
            "cash_end": closed.get("cash"),
            "delta": (closed.get("cash") or 0) - (start_cash or 0),
            "log": log,
        }

    def end_day(self, services: dict[str, bool] | None = None, timeout: float = 25.0) -> dict[str, Any]:
        """Close the shop, configure night services, and advance the day."""
        self.ensure_closed()
        day_before = self.dump().get("meta", {}).get("day")

        self.act("act.end_of_day_open")
        self.wait_until(lambda: self.live.ask("read EndOfDayUIManager.IsOpen").get("value") == "True", 4)

        for service_id, on in (services or {}).items():
            self.act(f"act.set_service {service_id} {1 if on else 0}")

        self.act("act.end_of_day_confirm")
        advanced = self.wait_until(
            lambda: self.dump().get("meta", {}).get("day") != day_before, timeout=timeout
        )
        return {
            "ok": advanced,
            "day_before": day_before,
            "day_after": self.dump().get("meta", {}).get("day"),
        }
