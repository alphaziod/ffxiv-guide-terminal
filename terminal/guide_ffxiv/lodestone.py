"""Official FFXIV news from the Lodestone: events, maintenance, Live Letters, updates and world status.

Sources (official, public, no account): the Lodestone Atom feeds `/lodestone/news/news.xml` (notices and
maintenance) and `/lodestone/news/topics.xml` (topics: events, campaigns, Live Letters, updates), and the
world status page `/lodestone/worldstatus/`. Nothing about the player is sent.

Dates are read only from the announcement text ("Du mercredi 18 novembre 2026 à 9h00 au mercredi 9 décembre
2026 à 15h59 (heure de Paris)"). When the text gives no date, none is shown: no estimate is ever presented as
official. Every entry keeps the exact sentence its dates come from and the link to the original announcement.

Cache: <data folder>/lodestone/, refreshed at most every 30 minutes (5 minutes for world status), in the
background; a failed download keeps the previous copy and says so.
"""

from __future__ import annotations

import html
import json
import re
import threading
import time
import urllib.request
import xml.etree.ElementTree as ET
from dataclasses import asdict, dataclass, field
from datetime import datetime, timedelta, timezone

try:
    from zoneinfo import ZoneInfo
except ImportError:  # pragma: no cover - Python < 3.9
    ZoneInfo = None

try:
    from . import i18n, paths
except ImportError:  # run as a plain script
    import i18n
    import paths

_ = i18n._

HOSTS = {"fr": "https://fr.finalfantasyxiv.com", "en": "https://eu.finalfantasyxiv.com",
         "de": "https://de.finalfantasyxiv.com", "ja": "https://jp.finalfantasyxiv.com"}
FEEDS = ("news", "topics")
FEED_LIFE = 30 * 60
WORLD_LIFE = 5 * 60
ATOM = "{http://www.w3.org/2005/Atom}"
USER_AGENT = "Mozilla/5.0 (compatible; GuideFFXIVTerminal; +https://github.com/alphaziod/ffxiv-guide-terminal)"

KINDS = {
    "maintenance": ("Maintenance", "⚙"), "live": ("Lettre du producteur LIVE", "◉"), "mogmog": ("Collection Mog Mog", "✿"),
    "evenement": ("Événement", "❋"), "mise-a-jour": ("Mise à jour", "⬆"), "incident": ("Incident", "⚠"),
    "boutique": ("Boutique", "¤"), "actualite": ("Actualité", "•"),
}


@dataclass
class Entry:
    id: str
    kind: str
    title: str
    url: str
    published: str
    summary: str
    start: str | None = None
    end: str | None = None
    dates: str = ""            # the official sentence the dates were read from
    feed: str = ""
    when: str = ""             # range | day | from | until | at (how the text states the date)
    start_time: bool = True    # False when the text gives the day but not the hour
    end_time: bool = True

    @property
    def start_at(self) -> datetime | None:
        return datetime.fromisoformat(self.start) if self.start else None

    @property
    def end_at(self) -> datetime | None:
        return datetime.fromisoformat(self.end) if self.end else None

    def state(self, now: datetime) -> str:
        """en cours | à venir | terminé | annoncé (no date in the text)."""
        start, end = self.start_at, self.end_at
        if self.when == "at" and start and not end:
            # One moment ("le 31 octobre à 16 h 15": a broadcast, a launch): over a few hours later, never "en cours" for weeks.
            return "à venir" if start > now else "en cours" if now - start < timedelta(hours=3) else "terminé"
        if end and end <= now:
            return "terminé"
        if start and start > now:
            return "à venir"
        if start or end:
            return "en cours"
        return "annoncé"


@dataclass
class WorldState:
    name: str
    center: str
    status: str
    category: str
    creation: bool | None


@dataclass
class Snapshot:
    language: str
    fetched: float = 0.0
    worlds_fetched: float = 0.0
    entries: list[Entry] = field(default_factory=list)
    worlds: list[WorldState] = field(default_factory=list)
    errors: list[str] = field(default_factory=list)


# --------------------------------------------------------------------------- dates (French Lodestone)

MONTHS = {"janvier": 1, "fevrier": 2, "février": 2, "mars": 3, "avril": 4, "mai": 5, "juin": 6, "juillet": 7, "aout": 8,
          "août": 8, "septembre": 9, "octobre": 10, "novembre": 11, "decembre": 12, "décembre": 12}
DAY = r"(?:(?:lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche)\s+)?"
DATE = DAY + r"(\d{1,2})(?:er)?\s+(" + "|".join(MONTHS) + r")\s+(\d{4})"
TIME = r"(\d{1,2})\s*h\s*(\d{2})?"
TO = r"(?:au|jusqu['’]au)"
PATTERNS = (
    ("range", re.compile(r"Du\s+" + DATE + r"(?:\s+à\s+" + TIME + r")?\s*,?\s+" + TO + r"\s+" + DATE + r"(?:\s+à\s+" + TIME + r")?", re.I)),
    ("day", re.compile(r"Le\s+" + DATE + r"\s+de\s+" + TIME + r"\s+à\s+" + TIME, re.I)),
    ("from", re.compile(r"(?:à partir du|dès le|débute le|commence(?:ra)? le|à compter du|disponible le)\s+" + DATE + r"(?:\s+à\s+" + TIME + r")?", re.I)),
    ("until", re.compile(r"(?:jusqu['’]au|jusqu['’]à la fin du)\s+" + DATE + r"(?:\s+à\s+" + TIME + r")?", re.I)),
    ("at", re.compile(DATE + r"\s+à\s+" + TIME, re.I)),
)


def _paris():
    if ZoneInfo is not None:
        try:
            return ZoneInfo("Europe/Paris")
        except Exception:  # noqa: BLE001 - tzdata missing (Windows without the tzdata package)
            pass
    return None


def _moment(day, month, year, hour=None, minute=None, *, end_of_day=False) -> datetime:
    """A Paris local time (the French Lodestone always writes Paris time) as an aware datetime."""
    month_number = MONTHS[month.lower()]
    if hour is None:
        hour, minute = (23, 59) if end_of_day else (0, 0)
    local = datetime(int(year), month_number, int(day), int(hour), int(minute or 0))
    zone = _paris()
    if zone is not None:
        return local.replace(tzinfo=zone)
    # Fallback without tzdata: Central European Time rules (last Sunday of March / October).
    def last_sunday(month_):
        last = datetime(int(year), month_, 31)
        return last - timedelta(days=(last.weekday() + 1) % 7)
    summer = last_sunday(3).replace(hour=2) <= local < last_sunday(10).replace(hour=3)
    return local.replace(tzinfo=timezone(timedelta(hours=2 if summer else 1)))


def read_dates(text: str) -> tuple[str | None, str | None, str]:
    """(start, end, sentence) read from an announcement; (None, None, "") when it states no date."""
    start, end, sentence, _ = read_dates_kind(text)
    return start, end, sentence


def stated_hours(text: str, when: str) -> tuple[bool, bool]:
    """Whether the start and end hours are written in the text (otherwise only the day is official)."""
    flat = re.sub(r"\s+", " ", text)
    for kind, pattern in PATTERNS:
        if kind != when:
            continue
        match = pattern.search(flat)
        if not match:
            break
        groups = match.groups()
        if kind == "range":
            return groups[3] is not None, groups[8] is not None
        if kind in {"from", "until"}:
            return groups[3] is not None, groups[3] is not None
        return True, True
    return True, True


def read_dates_kind(text: str) -> tuple[str | None, str | None, str, str]:
    flat = re.sub(r"\s+", " ", text)
    for kind, pattern in PATTERNS:
        match = pattern.search(flat)
        if not match:
            continue
        groups = match.groups()
        sentence = flat[max(0, match.start()):match.end() + 18].strip()
        if kind == "range":
            start = _moment(*groups[0:3], *groups[3:5])
            end = _moment(*groups[5:8], *groups[8:10], end_of_day=groups[8] is None)
            return start.isoformat(), end.isoformat(), sentence, kind
        if kind == "day":
            start = _moment(*groups[0:3], *groups[3:5])
            end = _moment(*groups[0:3], *groups[5:7])
            return start.isoformat(), end.isoformat(), sentence, kind
        if kind == "from":
            return _moment(*groups[0:3], *groups[3:5]).isoformat(), None, sentence, kind
        if kind == "until":
            return None, _moment(*groups[0:3], *groups[3:5], end_of_day=groups[3] is None).isoformat(), sentence, kind
        if kind == "at":
            return _moment(*groups[0:3], *groups[3:5]).isoformat(), None, sentence, kind
    return None, None, "", ""


def classify(title: str, feed: str) -> str:
    key = title.casefold()
    if "maintenance" in key:
        return "maintenance"
    if "lettre du producteur" in key or "letter from the producer" in key:
        return "live"
    if "mog mog" in key or "mogs voyageurs" in key or "moogle treasure" in key:
        return "mogmog"
    if any(word in key for word in ("événement", "evenement", "fête", "festival", "collaborat", "campagne", "event")):
        return "evenement"
    if any(word in key for word in ("mise à jour", "patch", "notes de version", "update")) and "boutique" not in key and "station mog" not in key:
        return "mise-a-jour"
    if any(word in key for word in ("problème", "incident", "résolu", "dysfonctionnement", "issue")):
        return "incident"
    if "boutique" in key or "station mog" in key:
        return "boutique"
    return "actualite"


def plain(markup: str) -> str:
    text = re.sub(r"<br\s*/?>|</p>|</li>|</h\d>", "\n", markup or "", flags=re.I)
    text = re.sub(r"<[^>]+>", "", text)
    text = html.unescape(text).replace("\xa0", " ")
    return re.sub(r"\n\s*\n+", "\n", text).strip()


def parse_feed(xml_text: str, feed: str) -> list[Entry]:
    root = ET.fromstring(xml_text)
    entries = []
    for node in root.findall(ATOM + "entry"):
        title = (node.findtext(ATOM + "title") or "").strip()
        links = [link.attrib.get("href", "") for link in node.findall(ATOM + "link")]
        # The announcement's own page (the first <link> of news.xml is shared by every entry).
        url = next((href for href in links if "/detail/" in href), links[0] if links else "")
        identifier = url.rstrip("/").rsplit("/", 1)[-1] if "/detail/" in url else (node.findtext(ATOM + "id") or title)
        content = plain(node.findtext(ATOM + "content") or node.findtext(ATOM + "summary") or "")
        start, end, sentence, when = read_dates_kind(content)
        start_time, end_time = stated_hours(content, when)
        entries.append(Entry(id=identifier, kind=classify(title, feed), title=title, url=url,
                             published=node.findtext(ATOM + "published") or "", summary=content[:1500],
                             start=start, end=end, dates=sentence, feed=feed, when=when, start_time=start_time, end_time=end_time))
    return entries


def parse_worlds(page: str) -> list[WorldState]:
    worlds = []
    for center_match in re.finditer(r'<h2 class="world-dcgroup__header">([^<]+)</h2>(.*?)</ul>\s*</li>', page, re.S):
        center, block = center_match.group(1).strip(), center_match.group(2)
        for item in re.finditer(r'world-list__status_icon">.*?data-tooltip="\s*([^"]*?)\s*">.*?world-list__world_name">\s*<p>([^<]+)</p>'
                                r'.*?world-list__world_category">\s*<p>([^<]*)</p>(.*?)</li>', block, re.S):
            status, name, category, rest = (part.strip() for part in item.groups())
            creation = True if "world-ic__available" in rest else False if "world-ic__unavailable" in rest else None
            worlds.append(WorldState(name, center, re.sub(r"\s+", " ", status), category, creation))
    return worlds


# --------------------------------------------------------------------------- cache and refresh


class Lodestone:
    def __init__(self, language: str | None = None):
        self.language = language or str(paths.settings().get("langue_lodestone") or "fr")
        if self.language not in HOSTS:
            self.language = "fr"
        self.lock = threading.Lock()
        self.folder = paths.data_dir() / "lodestone"
        self.snapshot = self._load()

    def _file(self):
        return self.folder / f"cache-{self.language}.json"

    def _load(self) -> Snapshot:
        try:
            raw = json.loads(self._file().read_text(encoding="utf-8"))
            return Snapshot(raw["language"], raw.get("fetched", 0), raw.get("worlds_fetched", 0),
                            [Entry(**entry) for entry in raw.get("entries", [])],
                            [WorldState(**world) for world in raw.get("worlds", [])], raw.get("errors", []))
        except (OSError, ValueError, KeyError, TypeError):
            return Snapshot(self.language)

    def _save(self):
        self.folder.mkdir(parents=True, exist_ok=True)
        temporary = self._file().with_suffix(".tmp")
        snapshot = self.snapshot
        temporary.write_text(json.dumps({"language": snapshot.language, "fetched": snapshot.fetched, "worlds_fetched": snapshot.worlds_fetched,
                                         "entries": [asdict(entry) for entry in snapshot.entries],
                                         "worlds": [asdict(world) for world in snapshot.worlds], "errors": snapshot.errors},
                                        ensure_ascii=False), encoding="utf-8")
        temporary.replace(self._file())

    @staticmethod
    def download(url: str) -> str:
        request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT, "Accept-Language": "fr,en;q=0.5"})
        with urllib.request.urlopen(request, timeout=12) as response:
            return response.read().decode("utf-8", "replace")

    def refresh(self, force: bool = False) -> Snapshot:
        """Downloads what is stale (blocking: call it from a worker thread). Keeps the old copy on failure."""
        with self.lock:
            now = time.time()
            host = HOSTS[self.language]
            changed = False
            errors = []
            if force or now - self.snapshot.fetched > FEED_LIFE:
                entries, ok = [], True
                for feed in FEEDS:
                    try:
                        entries += parse_feed(self.download(f"{host}/lodestone/news/{feed}.xml"), feed)
                    except Exception as error:  # noqa: BLE001 - network, XML: keep the previous copy
                        ok = False
                        errors.append(f"{feed}.xml : {type(error).__name__}")
                if ok:
                    self.snapshot.entries = dedupe(entries)
                    self.snapshot.fetched = now
                    changed = True
            if force or now - self.snapshot.worlds_fetched > WORLD_LIFE:
                try:
                    worlds = parse_worlds(self.download(f"{host}/lodestone/worldstatus/"))
                    if worlds:
                        self.snapshot.worlds = worlds
                        self.snapshot.worlds_fetched = now
                        changed = True
                    else:
                        errors.append("worldstatus : page illisible")
                except Exception as error:  # noqa: BLE001
                    errors.append(f"worldstatus : {type(error).__name__}")
            self.snapshot.errors = errors
            if changed or errors:
                try:
                    self._save()
                except OSError:
                    pass
            return self.snapshot


def dedupe(entries: list[Entry]) -> list[Entry]:
    """Newest first; a "… : Suite" update replaces the announcement it continues."""
    entries = sorted(entries, key=lambda entry: entry.published, reverse=True)
    seen, result = set(), []
    for entry in entries:
        key = re.sub(r"\s*:\s*(suite|mise à jour|update).*$", "", entry.title, flags=re.I).casefold()
        if (entry.id, entry.feed) in seen or (entry.kind == "maintenance" and key in seen):
            continue
        seen.add((entry.id, entry.feed))
        if entry.kind == "maintenance":
            seen.add(key)
        result.append(entry)
    return result


FRENCH_DAYS = ("lun.", "mar.", "mer.", "jeu.", "ven.", "sam.", "dim.")


def day_names() -> tuple[str, ...]:
    """Short weekday names in the language shown (Monday first)."""
    return (_("lun."), _("mar."), _("mer."), _("jeu."), _("ven."), _("sam."), _("dim."))


def short_date(moment: datetime, with_time: bool = True) -> str:
    # A date announced without an hour stays that calendar day: converting its midnight to another zone
    # would move it to the day before (UTC machines showed "lun. 30/11" for "mar. 01/12").
    local = moment.astimezone() if with_time else moment
    return f"{day_names()[local.weekday()]} {local:%d/%m}" + (f" {local:%H:%M}" if with_time else "")


def describe(entry: Entry, now: datetime) -> str:
    """How the announcement dates an entry, worded without adding anything: fin / début / le / jusqu'au."""
    start, end = entry.start_at, entry.end_at
    state = entry.state(now)
    if not start and not end:
        return _("date non annoncée dans le Lodestone")
    s_time, e_time = entry.start_time, entry.end_time
    if entry.when == "at":
        return _("le {date} ({quand})", date=short_date(start), quand=until_text(start, now))
    if state == "en cours":
        return (_("fin {date} ({quand})", date=short_date(end, e_time), quand=until_text(end, now)) if end
                else _("en cours · fin non annoncée dans le Lodestone"))
    if state == "à venir" and start:
        return (_("début {date}", date=short_date(start, s_time)) + (f" ({until_text(start, now)})" if s_time else "")
                + (_(" · fin {date}", date=short_date(end, e_time)) if end else ""))
    if end:
        return _("terminé {date}", date=short_date(end, e_time))
    return _("depuis le {date}", date=short_date(start, s_time))


def until_text(moment: datetime | None, now: datetime) -> str:
    if moment is None:
        return ""
    seconds = int((moment - now).total_seconds())
    past = seconds < 0
    seconds = abs(seconds)
    days, rest = divmod(seconds, 86400)
    hours, rest = divmod(rest, 3600)
    minutes = rest // 60
    if past:
        return (_("il y a {days} j {hours} h", days=days, hours=hours) if days
                else _("il y a {hours} h {minutes:02d}", hours=hours, minutes=minutes) if hours
                else _("il y a {minutes} min", minutes=max(1, minutes)))
    return (_("dans {days} j {hours} h", days=days, hours=hours) if days
            else _("dans {hours} h {minutes:02d}", hours=hours, minutes=minutes) if hours
            else _("dans {minutes} min", minutes=max(1, minutes)))


def report(snapshot: Snapshot, now: datetime, home_world: str = "") -> tuple[list[str], dict]:
    """Lines and JSON for `ffxiv-guide actualites` and the cockpit."""
    def view(entry: Entry) -> dict:
        state = entry.state(now)
        start, end = entry.start_at, entry.end_at
        return {"id": entry.id, "type": entry.kind, "titre": entry.title, "etat": state, "debut": entry.start, "fin": entry.end,
                "formeDate": entry.when, "quand": describe(entry, now),
                "debutDans": until_text(start, now) if start else None, "finDans": until_text(end, now) if end else None,
                "dates": entry.dates, "lien": entry.url, "publie": entry.published, "resume": entry.summary[:600], "source": "Lodestone officiel"}

    entries = [view(entry) for entry in snapshot.entries]
    timed = [entry for entry in entries if entry["type"] in {"evenement", "mogmog", "live", "maintenance", "mise-a-jour"}
             or (entry["type"] == "actualite" and entry["etat"] == "à venir")]
    def ongoing(entry):
        if entry["etat"] != "en cours" or entry["type"] == "maintenance":
            return False
        if entry["fin"]:
            return True
        # Start only, no end in the text: shown as ongoing for two weeks, then as a past announcement.
        return now - datetime.fromisoformat(entry["debut"]) < timedelta(days=14)
    current = [entry for entry in timed if ongoing(entry)]
    upcoming = sorted([entry for entry in timed if entry["etat"] == "à venir" and entry["type"] != "maintenance"],
                      key=lambda entry: entry["debut"] or "")
    maintenance = [entry for entry in entries if entry["type"] == "maintenance" and entry["etat"] in {"en cours", "à venir"}]
    world = next((asdict(state) for state in snapshot.worlds if state.name.casefold() == home_world.casefold()), None) if home_world else None
    age = (_("actualisé {quand}", quand=until_text(now - max(timedelta(0), now - datetime.fromtimestamp(snapshot.fetched, timezone.utc)), now))
           if snapshot.fetched else _("jamais téléchargé"))
    lines = [_("Actualités FFXIV — Lodestone officiel ({langue}), {age}.", langue=snapshot.language, age=age)]
    if snapshot.errors:
        lines.append(_("⚠ Téléchargement incomplet : {erreurs} (copie précédente conservée).", erreurs=" · ".join(_(error) for error in snapshot.errors)))
    if world:
        lines.append(_("Monde {name} ({center}) : {status}", name=world["name"], center=world["center"], status=world["status"])
                     + ("" if world["creation"] is None else _(" · création de personnage possible") if world["creation"]
                        else _(" · création de personnage impossible")) + ".")
    for title, group, key in ((_("En cours"), current, "finDans"), (_("À venir"), upcoming, "debutDans"), (_("Maintenances"), maintenance, "debutDans")):
        if group:
            lines.append(_("{titre} ({n}) :", titre=title, n=len(group)))
            for entry in group[:12]:
                lines.append(f"  - [{_(KINDS[entry['type']][0])}] {entry['titre']} · {entry['quand']}")
    news = [entry for entry in entries if entry not in current and entry not in upcoming and entry not in maintenance][:8]
    if news:
        lines.append(_("Dernières annonces ({n}) :", n=len(news)))
        lines.extend(f"  - {entry['titre']} · {entry['publie'][:10]}" for entry in news)
    lines.append(_("Sources : {hote}/lodestone/news/news.xml, topics.xml et /lodestone/worldstatus/.", hote=HOSTS[snapshot.language]))
    data = {"source": HOSTS[snapshot.language] + "/lodestone/", "langue": snapshot.language,
            "actualise": datetime.fromtimestamp(snapshot.fetched, timezone.utc).isoformat() if snapshot.fetched else None,
            "erreurs": snapshot.errors, "monde": world, "enCours": current, "aVenir": upcoming, "maintenances": maintenance,
            "annonces": news, "toutes": entries}
    return lines, data


# --------------------------------------------------------------------------- followed events (reminders)


def follows_file():
    return paths.data_dir() / "lodestone" / "suivis.json"


def followed() -> dict[str, dict]:
    """Announcements the player follows: id → {titre, fin, lien}. Used by the dashboard and `ff14 --veille`."""
    try:
        value = json.loads(follows_file().read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def toggle_follow(entry: dict) -> bool:
    """Follows or unfollows an announcement (dict from `report`). Returns True when now followed."""
    values = followed()
    if entry["id"] in values:
        del values[entry["id"]]
        state = False
    else:
        values[entry["id"]] = {"titre": entry["titre"], "fin": entry.get("fin"), "debut": entry.get("debut"), "lien": entry.get("lien")}
        state = True
    follows_file().parent.mkdir(parents=True, exist_ok=True)
    temporary = follows_file().with_suffix(".tmp")
    temporary.write_text(json.dumps(values, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(follows_file())
    return state


def alerts(snapshot: Snapshot, now: datetime, seen_ids: set[str]) -> list[dict]:
    """Notifications from official news: followed events ending soon, maintenance soon, new event or Live Letter."""
    result = []
    follows = followed()
    for entry in snapshot.entries:
        start, end = entry.start_at, entry.end_at
        if entry.id in follows and end and now < end:
            for hours in (24, 2):
                if end - now <= timedelta(hours=hours):
                    result.append({"id": f"lodestone:fin:{entry.id}:{hours}", "kind": "evenement", "title": _("Fin d’événement"),
                                   "text": _("{titre} se termine {quand} (Lodestone officiel).", titre=entry.title, quand=until_text(end, now))})
                    break
        if entry.kind == "maintenance" and start and timedelta(0) < start - now <= timedelta(hours=2):
            result.append({"id": f"lodestone:maintenance:{entry.id}", "kind": "maintenance", "title": _("Maintenance"),
                           "text": _("{titre} commence {quand}.", titre=entry.title, quand=until_text(start, now))})
        if entry.kind in {"evenement", "mogmog", "live"} and entry.state(now) in {"à venir", "en cours", "annoncé"} \
                and entry.id not in seen_ids:
            result.append({"id": f"lodestone:nouveau:{entry.id}", "kind": "lodestone", "title": _("Annonce officielle"),
                           "text": entry.title})
    return result


def official_events(snapshot: Snapshot, now: datetime) -> tuple[list[str], list[dict]]:
    """Official events (Lodestone, cached copy only: no download here) running now, for `evenements`.

    The game only knows its own festivals; collaborations and campaigns are announced on the Lodestone.
    """
    # Same rule as `actualites` (start-only announcements count as running for two weeks).
    current = {entry["id"] for entry in report(snapshot, now)[1].get("enCours", [])}
    running = [entry for entry in dedupe(snapshot.entries) if entry.kind == "evenement" and entry.id in current]
    if not snapshot.fetched:
        return [_("Annonces officielles : pas encore lues sur ce PC (`ffxiv-guide actualites` les télécharge).")], []
    age = max(0, int(time.time() - snapshot.fetched))
    fresh = _("Lodestone officiel, copie d’il y a {hours} h {minutes:02d} min", hours=age // 3600, minutes=age % 3600 // 60) if age >= 3600 else \
        _("Lodestone officiel, copie d’il y a {minutes} min", minutes=max(1, age // 60))
    if not running:
        return [_("Annonces officielles en cours : aucune ({fresh}).", fresh=fresh)], []
    lines = [_("Annonces officielles en cours ({fresh}) :", fresh=fresh)]
    lines += [f"  - {entry.title} — {describe(entry, now)}" for entry in running]
    return lines, [{"id": entry.id, "titre": entry.title, "quand": describe(entry, now), "lien": entry.url,
                    "fin": entry.end, "dates": entry.dates, "source": "Lodestone"} for entry in running]
