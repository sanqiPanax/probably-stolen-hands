"""Turn an Easy Save 3 file into the canonical state an AI can reason about.

Only fields the player can see in the UI are exposed (see ``docs/03-save-format.md``).
Everything here is read-only: nothing in this module writes to a save.
"""

from __future__ import annotations

import os
import time
from pathlib import Path
from typing import Any, Iterable

from . import es3

RELATIVE_SAVE_PATH = Path("AppData/LocalLow/Questing Goose Studio/Probably Stolen")


def save_dir() -> Path:
    """Where the game keeps its saves.

    Order: ``PSHANDS_SAVE_DIR`` env var, then ``%USERPROFILE%``, then the OS home.
    Raises a readable error instead of a bare RuntimeError when nothing resolves.
    """
    override = os.environ.get("PSHANDS_SAVE_DIR")
    if override:
        return Path(override)
    userprofile = os.environ.get("USERPROFILE")
    if userprofile:
        return Path(userprofile) / RELATIVE_SAVE_PATH
    home = os.environ.get("HOME")
    if home:
        return Path(home) / RELATIVE_SAVE_PATH
    try:
        return Path.home() / RELATIVE_SAVE_PATH
    except RuntimeError as exc:  # pragma: no cover - broken environment
        raise RuntimeError(
            "cannot locate the save directory; set PSHANDS_SAVE_DIR to it"
        ) from exc


def default_save_dir() -> Path:
    return save_dir()


WEEKDAYS = ["MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN"]

# playerStore key -> friendly area name
INVENTORY_AREAS: dict[str, str] = {
    "mainInvJSON": "main",
    "backInvJSON": "back",
    "showcaseInvJSON": "showcase",
    "docInvJSON": "documents",
    "soldInvJSON": "sold",
    "cassettePlayerInvJSON": "cassette",
    "vendingMachineInvJSON": "vending_machine",
    "vendingFountainInvJSON": "vending_fountain",
    "trashcanInvJSON": "trashcan",
    "hirelingInvJSON": "hireling",
    "hiddenInvJSON": "hidden",
}

CRIME_TYPES = [
    "CONTRABAND_TRAFFICKING",
    "WEAPON_TRAFFICKING",
    "ENDANGERMENT",
    "FENCING",
    "DRUG_TRAFFICKING",
    "CARD_TRAFFICKING",
]


def list_saves(directory: Path | None = None) -> list[dict[str, Any]]:
    """Every save file on disk, newest first, with a cheap header read."""
    d = directory or save_dir()
    out: list[dict[str, Any]] = []
    for p in sorted(d.glob("*.es3")):
        if not p.name.startswith("save_"):
            continue
        entry: dict[str, Any] = {
            "path": str(p),
            "name": p.name,
            "mtime": time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(p.stat().st_mtime)),
            "size_kb": round(p.stat().st_size / 1024, 1),
        }
        try:
            data = es3.load_unwrapped(p)
            ps = data.get("playerStore", {})
            entry["slot"] = ps.get("saveSlotId")
            entry["day"] = data.get("storeStation", {}).get("dayCounter")
            entry["cash"] = ps.get("playerCash")
        except Exception as exc:  # noqa: BLE001 - a broken save must not break listing
            entry["error"] = f"{type(exc).__name__}: {exc}"
        out.append(entry)
    out.sort(key=lambda e: e["mtime"], reverse=True)
    return out


def _tags(item: dict[str, Any]) -> list[str]:
    return [str(k) for k in item.get("_keys") or []]


def _flatten_area(blob: str, area: str) -> list[dict[str, Any]]:
    data = es3.loads(blob)
    items = data.get("saveItems") or []
    out: list[dict[str, Any]] = []
    for it in items:
        if not isinstance(it, dict) or "identifier" not in it:
            continue
        shape = it.get("itemShape") or {}
        count = it.get("unitCount") or 0
        unit_value = it.get("unitValue") or 0
        out.append(
            {
                "area": area,
                "unique_id": it.get("uniqueId"),
                "identifier": it.get("identifier"),
                "name": it.get("name"),
                "count": count,
                "unit_value": unit_value,
                "total_value": (unit_value or 0) * (count or 0),
                "tags": _tags(it),
                "pos": {
                    "x": shape.get("<minX>k__BackingField"),
                    "y": shape.get("<minY>k__BackingField"),
                    "w": shape.get("<width>k__BackingField"),
                    "h": shape.get("<height>k__BackingField"),
                },
            }
        )
    return out


def load_state(path: str | Path, *, include_items: bool = True) -> dict[str, Any]:
    """Build the canonical state dict for one save file."""
    p = Path(path)
    data = es3.load_unwrapped(p)
    ps = data.get("playerStore", {})
    station = data.get("storeStation", {})
    day = station.get("dayCounter")

    state: dict[str, Any] = {
        "save": {
            "path": str(p),
            "name": p.name,
            "slot": ps.get("saveSlotId"),
            "mtime": time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(p.stat().st_mtime)),
        },
        "meta": {
            "day": day,
            "weekday": WEEKDAYS[(day - 1) % 7] if isinstance(day, int) and day > 0 else None,
            "difficulty": ps.get("difficultyId"),
            "start_scenario": ps.get("startScenarioId"),
            "start_type": ps.get("startType"),
            "perks": ps.get("startingPerks"),
            "property_bought_at": ps.get("propertyBoughtAt"),
        },
        "money": {
            "cash": ps.get("playerCash"),
            "wild_favor": ps.get("wildFavor"),
            "loan": ps.get("loanValue"),
            "rent": {
                "due_in_days": ps.get("dayUntilRent"),
                "amount": ps.get("rentValue"),
                "starting": ps.get("startingRent"),
            },
            "run_stats": {
                "rent_paid": (ps.get("runStats") or {}).get("rentPaid"),
                "weeks_paid": (ps.get("runStats") or {}).get("rentWeeksPaid"),
                "weeks_missed": (ps.get("runStats") or {}).get("rentWeeksMissed"),
                "store_price": (ps.get("runStats") or {}).get("storePrice"),
            },
        },
        "risk": _risk(ps),
        "inventory_summary": {},
    }

    if include_items:
        by_area: dict[str, list[dict[str, Any]]] = {}
        for key, area in INVENTORY_AREAS.items():
            blob = ps.get(key)
            if not isinstance(blob, str) or not blob:
                continue
            try:
                by_area[area] = _flatten_area(blob, area)
            except Exception as exc:  # noqa: BLE001
                by_area[area] = []
                state["inventory_summary"].setdefault("errors", []).append(
                    f"{area}: {type(exc).__name__}: {exc}"
                )
        state["inventory"] = by_area
        state["inventory_summary"].update(
            {
                "areas": {
                    area: {
                        "count": sum(i["count"] or 0 for i in items),
                        "value": sum(i["total_value"] for i in items),
                        "stacks": len(items),
                    }
                    for area, items in by_area.items()
                },
                "total_stacks": sum(len(v) for v in by_area.values()),
                "total_units": sum(
                    sum(i["count"] or 0 for i in items) for items in by_area.values()
                ),
                "total_value": sum(
                    sum(i["total_value"] for i in items) for items in by_area.values()
                ),
            }
        )

    return state


def _risk(ps: dict[str, Any]) -> dict[str, Any]:
    sec = ps.get("secData") or {}
    crime_now = dict(zip(sec.get("crimeTypes") or CRIME_TYPES, sec.get("crimeAmount") or []))
    crime_hist = dict(zip(sec.get("crimeTypes") or CRIME_TYPES, sec.get("crimeAmountTotal") or []))
    reps: dict[str, Any] = {}
    for r in ps.get("storeReputations") or []:
        fid = r.get("factionId")
        if fid:
            reps[fid] = round(float(r.get("amount") or 0), 2)
    return {
        "evidence": sec.get("evidenceLevel"),
        "crime_now": crime_now,
        "crime_now_total": sum(v for v in crime_now.values() if isinstance(v, (int, float))),
        "crime_historical": crime_hist,
        "trackers": {
            "dirty_water": sec.get("dirtyWaterTracker"),
            "mislabeled_water": sec.get("mislabeledWaterTracker"),
            "bad_chem_fraud": sec.get("badChemTrackerFraud"),
            "bad_chem_endangerment": sec.get("badChemTrackerEndangerment"),
            "bribe": sec.get("bribeTracker"),
            "bad_ammo": sec.get("badAmmoTracker"),
        },
        "reputation": reps,
        "security_record_introduced": ps.get("isSecurityRecordIntroduced"),
    }


def top_items(state: dict[str, Any], *, area: str | None = None, limit: int = 10) -> list[dict]:
    """Highest total-value item stacks, optionally limited to one area."""
    inv = state.get("inventory") or {}
    pool: Iterable[dict] = (
        inv.get(area, []) if area else [i for items in inv.values() for i in items]
    )
    return sorted(pool, key=lambda i: i["total_value"], reverse=True)[:limit]


def day_report(state: dict[str, Any]) -> str:
    """A compact Chinese briefing — the thing a human or an LLM reads each morning."""
    m, money, risk = state["meta"], state["money"], state["risk"]
    lines = [
        f"【第 {m['day']} 天 / {m['weekday']}】  难度 {m['difficulty']}  开局 {m['start_scenario']}",
        f"现金 {money['cash']}   野性好感 {money['wild_favor']}   贷款 {money['loan']}",
        f"房租：{money['rent']['due_in_days']} 天后交 {money['rent']['amount']}"
        f"（起始 {money['rent']['starting']}，已交 {money['run_stats']['weeks_paid']} 周 / 欠 {money['run_stats']['weeks_missed']} 周）",
        "",
        f"证据 {risk['evidence']}/100   当前违法金额合计 {risk['crime_now_total']}",
    ]
    nonzero = {k: v for k, v in risk["crime_now"].items() if v}
    if nonzero:
        lines.append("  罪名：" + "、".join(f"{k}={v}" for k, v in nonzero.items()))
    hist = {k: v for k, v in risk["crime_historical"].items() if v}
    if hist:
        lines.append("  历史累计：" + "、".join(f"{k}={v}" for k, v in hist.items()))
    tr = {k: v for k, v in risk["trackers"].items() if v}
    if tr:
        lines.append("  追踪量：" + "、".join(f"{k}={v}" for k, v in tr.items()))
    if risk["reputation"]:
        lines.append("  声望：" + "、".join(f"{k.replace('FACTION_', '')}={v}" for k, v in risk["reputation"].items()))

    inv = state.get("inventory_summary") or {}
    if inv.get("areas"):
        lines.append("")
        lines.append(f"库存 {inv['total_stacks']} 堆 / {inv['total_units']} 件 / 估值 {inv['total_value']}")
        for area, s in sorted(inv["areas"].items(), key=lambda kv: -kv[1]["value"]):
            lines.append(f"  {area:18s} {s['stacks']:4d} 堆  估值 {s['value']:>8}")
        top = top_items(state, limit=5)
        if top:
            lines.append("  最值钱：")
            for it in top:
                lines.append(
                    f"    {it['name'][:20]:22s} x{it['count']:<3} @ {it['unit_value']} = {it['total_value']}"
                )
    return "\n".join(lines)
