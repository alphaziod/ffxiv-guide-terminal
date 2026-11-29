"""Universal search: one box for commands, game names (fr/en/de/ja) and your own shortcuts.

Game names come from the static cache written by the plugin (`cache construire`):
<plugin folder>/cache/statique/noms.json, entries [kind, id, fr, en, de, ja]. The file is read once,
in a worker thread, the first time a search needs it. Without it, search still finds commands and
offers "chercher comme quête / objet" so nothing depends on the cache.
"""

from __future__ import annotations

import difflib
import json
import threading
from dataclasses import dataclass
from pathlib import Path

try:
    from . import i18n, paths
    from .commands import VIEWS, normalize
except ImportError:  # run as a plain script
    import i18n
    import paths
    from commands import VIEWS, normalize

_ = i18n._

# What opening a found name does (game names → guide commands). Kinds without an action are skipped.
KIND_LABELS = {
    "quete": ("Quête", "quete"), "objet": ("Objet", "objet"), "mission": ("Mission", "objectif"),
    "monture": ("Monture", "collection"), "mascotte": ("Mini-familier", "collection"),
    "musique": ("Orchestrion", "collection"), "haut-fait": ("Haut fait", "hauts-faits"),
    "emote": ("Emote", "collection"), "lieu": ("Lieu", "zone"), "carte": ("Carte de Triple Triade", "triple-triade"),
    "accessoire": ("Accessoire", "collection"), "titre": ("Titre", "hauts-faits"), "monstre": ("Monstre", "butin"),
}


@dataclass(frozen=True)
class Hit:
    score: float
    label: str          # what the player reads
    detail: str         # second line (kind, other language)
    argv: tuple[str, ...]
    kind: str = ""      # category shown in front of the name (Quête, Objet, Monture…)


class NameIndex:
    """Lazily loaded name index. Thread-safe: the first caller loads, the others wait."""

    def __init__(self):
        self._lock = threading.Lock()
        self._entries: list[tuple[str, int, str, str, str, str, str]] | None = None
        self.source: Path | None = None
        self.error = ""
        self._exact: dict[str, tuple[str, int, str]] | None = None

    @staticmethod
    def location() -> Path:
        return paths.find_bridge().parent / "cache" / "statique" / "noms.json"

    def available(self) -> bool:
        return self._entries is not None or self.location().is_file()

    def load(self) -> list:
        with self._lock:
            if self._entries is None:
                path = self.location()
                entries = []
                try:
                    raw = json.loads(path.read_text(encoding="utf-8"))
                    for entry in raw.get("entries", []):
                        kind, identifier, *names = entry
                        if kind not in KIND_LABELS or not names or not names[0]:
                            continue
                        fr = str(names[0])
                        en = str(names[1]) if len(names) > 1 and names[1] else ""
                        others = " ".join(str(name) for name in names[1:] if name)
                        entries.append((kind, int(identifier), fr, en, normalize(fr), normalize(en), normalize(others)))
                    self.source = path
                except (OSError, ValueError, TypeError) as error:
                    self.error = str(error)
                self._entries = entries
            return self._entries

    def search(self, query: str, limit: int = 25) -> list[Hit]:
        key = normalize(query).strip()
        if len(key) < 2:
            return []
        entries = self.load()
        words = key.split()
        found: list[Hit] = []
        for kind, identifier, fr, en, norm_fr, norm_en, norm_other in entries:
            if norm_fr == key or norm_en == key:
                score = 1.0
            elif norm_fr.startswith(key) or norm_en.startswith(key):
                score = 0.9 - min(len(norm_fr) - len(key), 40) / 400
            elif all(word in norm_fr for word in words):
                score = 0.75 - min(len(norm_fr), 60) / 600
            elif all(word in norm_other for word in words):
                score = 0.6
            else:
                continue
            found.append(self._hit(kind, identifier, fr, en, score))
        if len(found) < 5 and len(key) >= 4:
            # Typo tolerance on French names: closest spellings.
            # Same first letter only: keeps the fuzzy pass fast on ~100 000 names.
            names = {norm_fr: (kind, identifier, fr, en) for kind, identifier, fr, en, norm_fr, _, _ in entries
                     if norm_fr[:1] == key[:1]}
            for close in difflib.get_close_matches(key, names.keys(), n=8, cutoff=0.78):
                kind, identifier, fr, en = names[close]
                found.append(self._hit(kind, identifier, fr, en, 0.5))
        found.sort(key=lambda hit: (-hit.score, hit.label))
        unique, seen = [], set()
        for hit in found:
            if hit.argv not in seen:
                seen.add(hit.argv)
                unique.append(hit)
        return unique[:limit]

    def names_in(self, text: str, kinds=("objet", "quete"), limit: int = 2) -> list[tuple[str, int, str]]:
        """Exact game names quoted inside a sentence ("acheter Teinture rose pastel ?"), longest first:
        (kind, id, French name). Used to join the guide's data to a free question."""
        entries = self.load()
        if self._exact is None:
            exact: dict[str, tuple[str, int, str]] = {}
            for kind, identifier, fr, _en, norm_fr, norm_en, _ in entries:
                if kind in ("objet", "quete"):
                    for name in (norm_fr, norm_en):
                        if len(name) >= 4:
                            exact.setdefault(name, (kind, identifier, fr))
            self._exact = exact
        words = normalize(text).replace("?", " ").replace("!", " ").replace(",", " ").split()
        found, used = [], set()
        for size in range(min(8, len(words)), 0, -1):
            for start in range(0, len(words) - size + 1):
                if any(index in used for index in range(start, start + size)):
                    continue
                hit = self._exact.get(" ".join(words[start:start + size]))
                if hit and hit[0] in kinds and hit not in found:
                    found.append(hit)
                    used.update(range(start, start + size))
                    if len(found) >= limit:
                        return found
        return found

    @staticmethod
    def _hit(kind, identifier, fr, en, score) -> Hit:
        label, command = KIND_LABELS[kind]
        label = _(label)
        argv = (command, str(identifier)) if command in {"quete", "objet"} else (command, fr)
        detail = label + (f" · {en}" if en and normalize(en) != normalize(fr) else "") + f" · #{identifier}"
        return Hit(score, fr, detail, argv, label)


NAMES = NameIndex()


def command_hits(query: str, limit: int = 12) -> list[Hit]:
    """Views of the registry whose name, label or help match."""
    key = normalize(query).strip()
    hits = []
    for view in VIEWS:
        haystack = normalize(f"{view.key} {view.label} {view.category} {view.submenu} {view.command.help}")
        if not key:
            score = 0.3
        elif normalize(view.label) == key or view.key == key:
            score = 1.1
        elif normalize(view.label).startswith(key) or view.key.startswith(key):
            score = 0.95
        elif all(word in haystack for word in key.split()):
            score = 0.7
        else:
            continue
        hits.append(Hit(score, view.label, f"{view.category} · {view.command.help}", view.argv, _("Commande")))
    hits.sort(key=lambda hit: -hit.score)
    return hits[:limit]


def fallback_hits(query: str) -> list[Hit]:
    """Always possible: look the text up as a quest or an item (an id opens both directly)."""
    text = query.strip().lstrip("#")
    if text.isdigit():
        return [Hit(0.9, _("Quête n° {id}", id=text), _("Fiche quête par identifiant"), ("quete", text)),
                Hit(0.89, _("Objet n° {id}", id=text), _("Fiche objet par identifiant"), ("objet", text))]
    if len(text) < 2:
        return []
    return [Hit(0.2, _("Chercher « {text} » comme quête", text=text), _("Fiche quête"), ("quete", text)),
            Hit(0.19, _("Chercher « {text} » comme objet", text=text), _("Fiche objet"), ("objet", text))]
