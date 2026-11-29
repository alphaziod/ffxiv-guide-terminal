"""Gil earned while farming (`ffxiv-guide gainfarm demarre|arrete`, shown on the `farmgils` page).

The plugin gives the current gil balance (`gils`); this file keeps the balance at the start and each reading,
so the page can say what the session brought so far. It is the NET change: anything bought meanwhile counts.
"""

from __future__ import annotations

import json
import time

try:
    from . import i18n, paths
except ImportError:  # run as a plain script
    import i18n
    import paths

_ = i18n._


def file():
    return paths.data_dir() / "farm-gils.json"


def load() -> dict | None:
    try:
        value = json.loads(file().read_text(encoding="utf-8"))
        return value if isinstance(value, dict) and value.get("actif") else None
    except (OSError, ValueError):
        return None


def save(value: dict | None) -> None:
    file().parent.mkdir(parents=True, exist_ok=True)
    temporary = file().with_suffix(".tmp")
    temporary.write_text(json.dumps(value or {"actif": False}, ensure_ascii=False), encoding="utf-8")
    temporary.replace(file())


def start(gils: int, now: float | None = None) -> dict:
    now = time.time() if now is None else now
    value = {"actif": True, "debut": now, "gilsDebut": gils, "releves": [[now, gils]]}
    save(value)
    return value


def record(gils: int, now: float | None = None) -> dict | None:
    """Adds a reading (at most one per 20 s) and returns the session summary, or None when no session runs."""
    value = load()
    if value is None:
        return None
    now = time.time() if now is None else now
    readings = value.setdefault("releves", [])
    if not readings or now - readings[-1][0] >= 20 or readings[-1][1] != gils:
        readings.append([now, gils])
        del readings[:-500]
        save(value)
    return summary(value, gils, now)


def summary(value: dict, gils: int, now: float) -> dict:
    gained = gils - int(value.get("gilsDebut", gils))
    minutes = max(0.0, (now - float(value.get("debut", now))) / 60)
    rate = gained / (minutes / 60) if minutes >= 1 else None
    best = max((reading[1] for reading in value.get("releves", [])), default=gils)
    return {"debut": value.get("debut"), "minutes": round(minutes, 1), "gilsDebut": value.get("gilsDebut"), "gils": gils,
            "gain": gained, "parHeure": round(rate) if rate is not None else None, "releves": len(value.get("releves", [])),
            "maximum": best}


def text(info: dict) -> list[str]:
    started = time.strftime("%H:%M", time.localtime(info["debut"])) if info.get("debut") else "?"
    duration = int(info["minutes"])
    def spaced(number: int, sign: str = "") -> str:
        return f"{number:{sign},}".replace(",", " ")

    lines = [_("Suivi du farm depuis {debut} ({heures} h {minutes:02d}) : {gain} gils", debut=started, heures=duration // 60,
               minutes=duration % 60, gain=spaced(info["gain"], "+"))
             + (_(" · ≈ {rythme} gils/h", rythme=spaced(info["parHeure"])) if info.get("parHeure") is not None
                else _(" · moins d’une minute, pas encore de rythme"))
             + _(" (solde {solde} gils, variation nette : tes achats comptent aussi).", solde=spaced(info["gils"]))]
    return lines
