"""Turn guide replies into compact, sortable cockpit documents.

The plugin deliberately keeps ``lines`` as its stable human-readable fallback.
When ``data`` is available we prefer it, while preserving every original line in
the reply for the raw-detail drawer owned by the TUI.
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Any, Iterable

try:
    from . import i18n
except ImportError:  # run as a script (tui.py)
    import i18n

_ = i18n._


COORDINATES = re.compile(r"\bX\s*[-−]?\d+(?:[.,]\d+)?\s*[·,;/]\s*Y\s*[-−]?\d+(?:[.,]\d+)?\b", re.IGNORECASE)
IDENTIFIER = re.compile(r"\[#(?P<id>\d+)\]")
QUANTITY = re.compile(r"[×x](?P<amount>\d[\d\s\u00a0\u202f]*)")
QUEST_ROW = re.compile(
    r"^\s*(?:[-–]\s*)?(?:\[(?P<state>[^]]+)\]\s*)?(?P<name>.+?)\s*\[#(?P<id>\d+)\](?P<rest>.*)$"
)


def _alternatives(*markers: str, extra: tuple[str, ...] = ()) -> str:
    """Regex alternation of every language's version of the French markers (longest first)."""
    words = list(extra)
    for marker in markers:
        words += [re.escape(form) for form in i18n.forms(marker)]
    return "|".join(sorted(dict.fromkeys(words), key=len, reverse=True))


def gils_pattern() -> re.Pattern:
    """An amount of gils as the plugin words it, in the current or any other language."""
    return re.compile(r"(?:≈\s*)?(?P<amount>\d[\d\s\u00a0\u202f]*)\s*(?:" + _alternatives("gils", extra=("gils?",)) + ")", re.IGNORECASE)


def level_pattern() -> re.Pattern:
    return re.compile(r"(?:" + _alternatives("niv.", "niveau") + r")\s*(?P<level>\d+)", re.IGNORECASE)


def marker_prefix(text: str, *markers: str, fold: bool = False) -> str:
    """The version (in any language) of one of the French markers that the text starts with, else "".
    With fold, the text is already casefolded and so are the markers."""
    for marker in markers:
        for form in i18n.forms(marker):
            if text.startswith(form.casefold() if fold else form):
                return form.casefold() if fold else form
    return ""


def starts_with_marker(text: str, *markers: str, fold: bool = False) -> bool:
    return bool(marker_prefix(text, *markers, fold=fold))


@dataclass(frozen=True)
class Row:
    cells: tuple[Any, ...]
    details: tuple[str, ...] = ()
    open: tuple[str, ...] = ()
    marker: tuple[str, ...] = ()


@dataclass(frozen=True)
class Section:
    title: str
    columns: tuple[str, ...]
    rows: tuple[Row, ...]


@dataclass(frozen=True)
class Document:
    summary: str
    sections: tuple[Section, ...] = ()


QUEST_MODES = {"journal", "zone", "quete", "suite"}
MAP_MODES = {"carte", "chasse"}
# "Nom — Zone (X 16.5 · Y 10.4)": one marked point as the plugin words it.
MAP_POINT = re.compile(r"^(?P<name>.+?)\s+—\s+(?P<zone>.+?)\s*\((?P<coords>X\s*[-−]?\d+(?:[.,]\d+)?\s*·\s*Y\s*[-−]?\d+(?:[.,]\d+)?)\)\s*\.?$")


def split_outside(text: str, separator: str = " · ", limit: int = -1) -> list[str]:
    """Splits on the separator, except inside parentheses: "(X 16.5 · Y 10.4)" stays whole."""
    parts, depth, start, index = [], 0, 0, 0
    while index < len(text):
        char = text[index]
        if char in "([":
            depth += 1
        elif char in ")]" and depth:
            depth -= 1
        elif depth == 0 and text.startswith(separator, index) and (limit < 0 or len(parts) < limit):
            parts.append(text[start:index])
            index += len(separator)
            start = index
            continue
        index += 1
    parts.append(text[start:])
    return parts


def map_points(reply, data=None) -> Section | None:
    """Rows of a `carte`/`chasse` answer: one row per point with its full name, zone and both coordinates."""
    data = data if data is not None else getattr(reply, "data", None)
    argv = tuple(getattr(reply, "argv", ()))
    rows: list[Row] = []
    if isinstance(data, dict) and isinstance(data.get("points"), list):
        for point in data["points"]:
            if isinstance(point, dict):
                x, y = point.get("x"), point.get("y")
                coords = (f"X {float(x):.1f} · Y {float(y):.1f}" if isinstance(x, (int, float)) and isinstance(y, (int, float))
                          else str(point.get("coordonnees") or "—"))
                rows.append(Row((str(point.get("nom") or "—"), str(point.get("zone") or "—"), coords), (), (), argv))
    else:
        for line in reply.lines[1:]:
            stripped = str(line).strip()
            if not stripped.startswith(("- ", "• ")):
                continue
            match = MAP_POINT.match(stripped[2:].strip())
            if match:
                rows.append(Row((match["name"].strip(), match["zone"].strip(), match["coords"].replace("−", "-")), (stripped[2:],), (), argv))
            else:
                rows.append(Row((stripped[2:].strip(), "—", "—"), (stripped[2:],), (), argv))
    if not rows:
        return None
    return Section(_("Points marqués"), (_("Point"), _("Zone"), _("Coordonnées")), tuple(rows))
ITEM_MODES = {
    "objet", "butin", "vente", "transfo", "inventaire", "ventes", "prix", "liquidite",
    "arbitrage", "investissement", "vendeur", "mirage",
}

LABELS = {
    "nom": "Nom", "objet": "Objet", "type": "Type", "mission": "Mission", "etat": "État",
    "categorie": "Catégorie", "fiabilite": "Source", "progression": "Progression", "gain": "Gain",
    "resetLocal": "Échéance", "reset": "Échéance", "local": "Heure locale", "utc": "UTC",
    "quantite": "Quantité", "plafond": "Plafond", "contenu": "Contenu", "total": "Total",
    "debloques": "Débloqués", "termines": "Terminés", "niveau": "Niveau", "niveauObjet": "Niv. objet",
    "deblocage": "Déblocage", "servant": "Servant", "prix": "Prix", "moinsCherMonde": "Moins cher",
    "source": "Source", "titre": "Titre", "texte": "Détail", "kind": "Type", "nature": "Nature",
    "detail": "Détail", "monde": "Monde", "minimum": "Minimum", "mediane": "Médiane",
    "ventesParJour": "Ventes/jour", "unitesParJour": "Unités/jour", "verdict": "Verdict",
    "obtenus": "Obtenus", "observes": "Observés", "pourcentage": "%", "extension": "Extension",
    "zone": "Zone", "position": "Position", "emote": "Émote", "meteo": "Météo", "heures": "Heures",
    "difficulte": "Difficulté", "facile": "Facile", "rang": "Rang", "reputation": "Réputation",
    "compteur": "Compteur", "limite": "Limite", "recompense": "Récompense", "eligibilite": "Éligibilité",
}

DETAIL_KEYS = {
    "cle", "commentFaire", "deblocage", "eligibilite", "recompense", "limite", "lieu", "objectifs",
    "sources", "objets", "aTerminer", "hypothese", "releve", "derniereVente", "position", "description",
}
ITEM_ID_KEYS = ("objet", "item", "itemId")


def _label(key: str) -> str:
    return _(LABELS[key]) if key in LABELS else _humanize(key)


def _mode(reply) -> str:
    return str(reply.argv[0]) if getattr(reply, "argv", ()) else str(getattr(reply, "command", "")).split(" ", 1)[0]


def _integer(text: str | None) -> int | None:
    if not text:
        return None
    digits = re.sub(r"\D", "", text)
    return int(digits) if digits else None


def _summary(reply) -> str:
    return next((line.strip() for line in reply.lines if str(line).strip()), _("Aucune donnée à afficher."))


def _primitive(value: Any) -> bool:
    return value is None or isinstance(value, (str, int, float, bool))


def _display(value: Any) -> Any:
    if value is None:
        return "—"
    if isinstance(value, bool):
        return _("oui") if value else _("non")
    return value


def _details(data: dict[str, Any], excluded: Iterable[str]) -> tuple[str, ...]:
    lines: list[str] = []
    for key, value in data.items():
        if key in excluded or value in (None, "", [], {}):
            continue
        label = _label(key)
        if isinstance(value, list):
            rendered = " · ".join(_flatten(item) for item in value)
        elif isinstance(value, dict):
            rendered = " · ".join(_("{label} : {value}", label=_label(k), value=_flatten(v)) for k, v in value.items())
        else:
            rendered = str(_display(value))
        if rendered:
            lines.append(_("{label} : {value}", label=label, value=rendered))
    return tuple(lines)


def _flatten(value: Any) -> str:
    if isinstance(value, dict):
        return ", ".join(f"{_label(k)} {str(_display(v))}" for k, v in value.items() if _primitive(v))
    if isinstance(value, list):
        return ", ".join(_flatten(item) for item in value)
    return str(_display(value))


def _humanize(key: str) -> str:
    text = re.sub(r"(?<!^)([A-Z])", r" \1", key).replace("_", " ")
    return text[:1].upper() + text[1:]


def _id(data: dict[str, Any], keys: Iterable[str]) -> str | None:
    for key in keys:
        value = data.get(key)
        if type(value) is int and value > 0:
            return str(value)
        if isinstance(value, str) and value.isdigit() and int(value) > 0:
            return value
    return None


def _actions(mode: str, data: dict[str, Any]) -> tuple[tuple[str, ...], tuple[str, ...]]:
    item_id = _id(data, ITEM_ID_KEYS)
    position = str(data.get("position") or data.get("lieu") or "")
    name = data.get("nom")
    if item_id:
        opened = ("objet", item_id)
        points = data.get("points")
        if mode == "peche" and isinstance(name, str) and isinstance(points, list) and any(
            isinstance(point, dict) and COORDINATES.search(str(point.get("coordonnees"))) for point in points
        ):
            return opened, ("peche", name, "--carte")
        return opened, ("carte", "objet", item_id) if COORDINATES.search(position) else ()
    if mode == "exploration" and data.get("observe") is not True and data.get("zone") and COORDINATES.search(position):
        return (), ("exploration", str(data["zone"]), "--carte")
    # Generic collection ids are catalogue ids. Quest ids are usable only in quest responses.
    quest_id = _id(data, ("quete", "id")) if mode in QUEST_MODES else None
    if quest_id:
        return ("quete", quest_id), ("carte", "quete", quest_id) if COORDINATES.search(position) else ()
    return (), ()


def _choose_columns(rows: list[dict[str, Any]], preferred: tuple[str, ...] = ()) -> tuple[str, ...]:
    present = {key for row in rows for key, value in row.items() if _primitive(value) and key not in DETAIL_KEYS}
    selected = [key for key in preferred if key in present]
    for key in ("nom", "titre", "mission", "contenu", "type", "etat", "progression", "quantite", "plafond",
                "niveau", "niveauObjet", "total", "debloques", "termines", "prix", "minimum", "mediane",
                "ventesParJour", "pourcentage", "fiabilite", "local"):
        if key in present and key not in selected:
            selected.append(key)
    # Keep tables readable on a secondary screen. Everything else remains in details.
    return tuple(selected[:7] or sorted(present)[:6])


def _dict_rows(title: str, values: list[dict[str, Any]], mode: str,
               preferred: tuple[str, ...] = ()) -> Section | None:
    if not values:
        return None
    keys = _choose_columns(values, preferred)
    if not keys:
        return None
    rows: list[Row] = []
    for value in values:
        opened, marker = _actions(mode, value)
        rows.append(Row(tuple(_display(value.get(key)) for key in keys), _details(value, keys), opened, marker))
    return Section(title, tuple(_label(key) for key in keys), tuple(rows))


def _activity_section(values: list[dict[str, Any]], mode: str) -> Section | None:
    section = _dict_rows(_("Activités"), values, mode,
                         ("nom", "etat", "progression", "compteur", "resetLocal", "valeur", "dureeMinutes"))
    if section is None:
        return None
    rows = []
    for value, row in zip(values, section.rows):
        key = value.get("cle")
        rows.append(Row(row.cells, row.details, ("activite", str(key)) if key else row.open, row.marker))
    return Section(section.title, section.columns, tuple(rows))


def _nested_sections(key: str, value: dict[str, Any], mode: str) -> list[Section]:
    """Expose one nested record and its record lists without losing new fields."""
    sections: list[Section] = []
    primitive = {name: item for name, item in value.items() if _primitive(item)}
    if primitive:
        section = _dict_rows(_humanize(key), [primitive], mode)
        if section:
            sections.append(section)
    for child_key, child in value.items():
        if isinstance(child, list) and child and all(isinstance(row, dict) for row in child):
            section = _dict_rows(_humanize(child_key), child, mode)
            if section:
                sections.append(section)
        elif isinstance(child, dict):
            sections.extend(_nested_sections(child_key, child, mode))
    return sections


def _structured(reply) -> tuple[Section, ...]:
    data = reply.data
    mode = _mode(reply)
    if data is None or data == [] or data == {}:
        return ()
    if isinstance(data, list):
        values = [row for row in data if isinstance(row, dict)]
        if not values:
            return ()
        if mode in {"quotidien", "hebdo", "priorites", "activite"}:
            section = _activity_section(values, mode)
        elif mode == "monnaies":
            section = _dict_rows(_("Monnaies"), values, mode, ("nom", "quantite", "plafond"))
        elif mode == "reset":
            section = _dict_rows(_("Échéances"), values, mode, ("nom", "local", "fiabilite"))
        elif mode in {"farm", "endgame"}:
            section = _dict_rows(_("Progression des contenus"), values, mode,
                                 ("contenu", "debloques", "total", "termines"))
        elif mode == "contenus":
            section = _dict_rows(_("Contenus à débloquer"), values, mode,
                                 ("type", "mission", "niveau", "niveauObjet"))
        elif mode == "alertes":
            section = _dict_rows(_("Alertes"), values, mode, ("title", "kind", "text"))
        else:
            section = _dict_rows(_("Résultats"), values, mode)
        return (section,) if section else ()
    if not isinstance(data, dict):
        return ()

    sections: list[Section] = []
    # Known container fields get meaningful titles and tables. Scalar siblings stay
    # visible as a compact overview rather than being discarded.
    containers = {
        "collections": "Collections", "manquants": "Éléments manquants", "resultats": "Résultats",
        "panoramas": "Panoramas", "poissons": "Poissons", "extensions": "Extensions",
        "pistes": "Pistes de gils", "conversions": "Conversions", "garantis": "Gains garantis",
        "gilsParHeure": "Gils par heure", "annonces": "Annonces", "opportunites": "Opportunités",
        "achats": "Plan d’achat", "vendeurs": "Vendeurs", "autres": "Autres mondes",
        "objets": "Objets", "series": "Séries", "peuples": "Peuples alliés",
        "apparences": "Apparences", "bahutManquants": "Bahut manquant", "parties": "Parties du cache",
    }
    consumed: set[str] = set()
    for key, title in containers.items():
        value = data.get(key)
        if isinstance(value, list) and value and all(isinstance(row, dict) for row in value):
            section = _dict_rows(_(title), value, mode)
            if section:
                sections.append(section)
                consumed.add(key)
    # Some endpoints return a single item record. Its nested arrays have already
    # become sections, and the primitive part becomes a one-row fiche.
    primitive = {key: value for key, value in data.items() if _primitive(value) and key not in consumed}
    if primitive:
        title = str(primitive.get("nom") or primitive.get("titre") or _("Vue d’ensemble"))
        section = _dict_rows(title, [primitive], mode)
        if section:
            sections.insert(0, section)
    # Unknown list-of-record fields remain discoverable without teaching the UI a
    # new schema every time the plugin adds one.
    for key, value in data.items():
        if key in consumed or not isinstance(value, list) or not value or not all(isinstance(row, dict) for row in value):
            continue
        section = _dict_rows(_humanize(key), value, mode)
        if section:
            sections.append(section)
    for key, value in data.items():
        if isinstance(value, dict):
            sections.extend(_nested_sections(key, value, mode))
    return tuple(sections)


def _text_columns(mode: str) -> tuple[str, ...]:
    if mode in QUEST_MODES:
        return (_("Quête"), _("État"), _("Niveau"))
    if mode in ITEM_MODES:
        return (_("Objet"), _("Quantité"), _("Valeur"))
    if mode == "vol":
        return (_("Vent ou quête"), _("État"), _("Niveau"))
    return (_("Résultat"), _("Valeur"), _("État"))


def _heading(line: str) -> bool:
    stripped = line.strip()
    return bool(stripped and not line[:1].isspace() and not IDENTIFIER.search(stripped)
                and (stripped.endswith(":") or re.search(r"\(\d+\)", stripped)))


def _parse_text(reply) -> tuple[Section, ...]:
    mode = _mode(reply)
    sections: list[Section] = []
    title = _("Résultats")
    current: list[dict[str, Any]] = []
    row: dict[str, Any] | None = None

    def finish_row() -> None:
        nonlocal row
        if row:
            current.append(row)
            row = None

    def finish_section() -> None:
        finish_row()
        if not current:
            return
        result: list[Row] = []
        for value in current:
            identifier = value.get("id")
            details = tuple(value["details"])
            opened: tuple[str, ...] = ()
            marker: tuple[str, ...] = ()
            raw_normalized = value["raw"].lstrip(" -–").casefold()
            source_quest = starts_with_marker(raw_normalized, "récompense de quête", fold=True) or raw_normalized.startswith("recompense de quete")
            flight_quest = mode == "vol" and starts_with_marker(raw_normalized, "quête de vol", "quête bleue de vol", "épopée :", fold=True)
            quest_item = mode in QUEST_MODES and value.get("item")
            if identifier and (quest_item or mode in ITEM_MODES and not source_quest):
                opened = ("objet", identifier)
                marker = ("carte", "objet", identifier) if any(COORDINATES.search(line) for line in details) else ()
            elif identifier and (mode in QUEST_MODES or source_quest or flight_quest):
                opened = ("quete", identifier)
                marker = ("carte", "quete", identifier) if any(COORDINATES.search(line) for line in details) else ()
            elif mode == "vol" and starts_with_marker(raw_normalized, "vent du terrain", fold=True) and any(
                COORDINATES.search(line) for line in (value["raw"], *details)
            ):
                query = tuple(str(part) for part in getattr(reply, "argv", ())[1:] if not str(part).startswith("--"))
                marker = ("carte", "vents", *(query or ("ici",)))
            result.append(Row((value["name"], value["second"], value["third"]), details, opened, marker))
        sections.append(Section(title.rstrip(":"), _text_columns(mode), tuple(result)))
        current.clear()

    # First line is the summary. It may also be a legitimate single-item row, so
    # include it when it carries a typed identifier.
    for index, source in enumerate(reply.lines):
        line = str(source).rstrip()
        if not line or line.startswith("--- commande") or line.startswith("--- code de sortie"):
            continue
        if _heading(line) and index > 0:
            finish_section()
            title = line.strip()
            continue
        stripped = line.strip()
        required = marker_prefix(stripped, "Objets demandés au cours de la quête : ") if mode in QUEST_MODES else ""
        if required:
            finish_row()
            owned = _alternatives("possédé")
            for part in re.finditer(r"(?P<name>[^·]+?)\s*\[#(?P<id>\d+)\]\s*·\s*(?P<owned>(?:" + owned + r")\s*\d+)", stripped[len(required):]):
                current.append({"name": part["name"].strip(), "id": part["id"], "second": part["owned"],
                                "third": "—", "details": [part["owned"]], "raw": part[0], "item": True})
            continue
        if mode in QUEST_MODES and starts_with_marker(stripped, "Suite :", "Une de ces quêtes alternatives", "Dernière terminée"):
            if row:
                row["details"].append(stripped)
            continue
        match = QUEST_ROW.match(line)
        if match:
            finish_row()
            rest = match.group("rest").strip(" ·—")
            state = (match.group("state") or split_outside(rest, " · ", 1)[0]).strip()
            gils, levels = gils_pattern(), level_pattern()
            amount = _integer(gils.search(line).group("amount")) if gils.search(line) else None
            quantity = _integer(QUANTITY.search(line).group("amount")) if QUANTITY.search(line) else None
            level = int(levels.search(line).group("level")) if levels.search(line) else None
            quest_item = mode in QUEST_MODES and bool(QUANTITY.match(rest)) and any(word in rest for word in i18n.forms("inventaire"))
            if quest_item:
                second, third = rest, "—"
            elif mode in QUEST_MODES or mode == "vol":
                second, third = state, level if level is not None else "—"
            else:
                second, third = quantity if quantity is not None else "—", amount if amount is not None else "—"
            row = {"name": match.group("name").strip(), "id": match.group("id"), "second": second,
                   "third": third, "details": [], "raw": line, "item": quest_item}
            if rest:
                row["details"].append(rest)
            continue
        if line.lstrip().startswith(("- ", "• ")):
            # A bullet is always its own entry, even when indented under a previous one.
            finish_row()
            clean = line.lstrip()[2:].strip()
            amount_match = gils_pattern().search(clean)
            row = {"name": split_outside(clean, " · ", 1)[0], "id": None, "second": "—",
                   "third": _integer(amount_match.group("amount")) if amount_match else "—",
                   "details": [clean], "raw": line}
        elif row and line[:1].isspace():
            row["details"].append(line.strip())
        elif row:
            row["details"].append(line.strip())
    finish_section()
    return tuple(sections)


def document(reply) -> Document:
    """Return the best structured view available for one guide reply."""
    if _mode(reply) in MAP_MODES and (points := map_points(reply)):
        return Document(_summary(reply), (points,))
    sections = _structured(reply)
    if not sections:
        sections = _parse_text(reply)
    return Document(_summary(reply), sections)
