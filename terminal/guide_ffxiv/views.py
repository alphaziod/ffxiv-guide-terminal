"""How each guide answer is shown in the cockpit: one presenter per kind of data.

`present(page_argv, replies, claude)` returns a Presentation: either tables (rows with their fiche
and actions) or a fiche/text with related links. Structured JSON (`data`) is used first; the text
lines are only parsed when a plugin too old to send `data` answered.

Actions are (label, argv, kind) with kind:
  open  → opens the guide command as a page      map  → changes markers on the game map
  note  → local manual note (stays on the page)   copy → copies argv[1] to the clipboard
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from datetime import datetime, timezone

from rich.text import Text

try:
    from .commands import COMMANDS, fiche_actions, normalize
    from .cockpit_data import IDENTIFIER, document, map_points
except ImportError:  # run as a plain script
    from commands import COMMANDS, fiche_actions, normalize
    from cockpit_data import IDENTIFIER, document, map_points

# Activity states in the order a player wants them, with a glyph and a colour.
STATES = {
    "à faire": (0, "●", "#f6c96b"), "en cours": (1, "◐", "#c7a6ff"), "à lancer": (1, "▸", "#ffb27a"),
    "à vérifier": (2, "?", "#7fd9e8"), "en attente": (3, "⧗", "#8ab8ff"), "répétable": (4, "∞", "#7fe0cf"),
    "fait": (5, "✓", "#8fe3a9"), "pas encore disponible": (6, "⊘", "#6b7a8c"),
}
DONE = Text("✓", style="#8fe3a9")
TODO = Text("●", style="#f6c96b")
CHECKLIST_MODES = {"quotidien", "hebdo", "priorites"}
ANTI_SPOILER = False   # set by the cockpit (Réglages): hide unfinished main-scenario quest names
FICHE_MODES = {"quete", "objet", "activite", "suivi", "perso", "diagnostic", "version", "objectif", "suite"}


@dataclass
class TRow:
    cells: list
    title: str
    details: list[str]
    actions: list[tuple[str, tuple[str, ...], str]]
    sort: list


@dataclass
class Table:
    key: str
    title: str
    columns: list[str]
    rows: list[TRow]
    drop: tuple[int, ...] = ()      # columns hidden first when the window is narrow (most dispensable first)


@dataclass
class Presentation:
    kind: str                                   # table | fiche | text
    summary: Text = field(default_factory=Text)
    tables: list[Table] = field(default_factory=list)
    links: list[tuple[str, tuple[str, ...], str]] = field(default_factory=list)
    default: str = ""                           # table shown first


# --------------------------------------------------------------------------- helpers


def display(value) -> str:
    if value is None:
        return "—"
    if isinstance(value, bool):
        return "Oui" if value else "Non"
    if isinstance(value, int):
        return f"{value:,}".replace(",", " ")
    if isinstance(value, float):
        integer, _, decimals = f"{value:,.2f}".partition(".")
        decimals = decimals.rstrip("0")
        return integer.replace(",", " ") + ("," + decimals if decimals else "")
    return str(value)


def sortable(value):
    """A key that sorts numbers as numbers and text without accents; empty values last."""
    if isinstance(value, Text):
        value = value.plain
    if isinstance(value, bool):
        return (1, str(value))
    if isinstance(value, (int, float)):
        return (0, float(value))
    text = str(value) if value is not None else ""
    if text in ("", "—"):
        return (3, "")
    if re.fullmatch(r"[\d\s  ]+", text):
        return (0, float(re.sub(r"\D", "", text)))
    return (1, normalize(text))


def bar(done: float, total: float, width: int = 12) -> Text:
    ratio = 0.0 if not total or total <= 0 else max(0.0, min(1.0, done / total))
    filled = round(ratio * width)
    text = Text("█" * filled, style="#b48cff")
    text.append("░" * (width - filled), style="#3a3550")
    text.append(f" {round(ratio * 100):>3} %", style="#d8d0f0")
    return text


def coords(item: dict) -> str:
    x, y = item.get("x"), item.get("y")
    return f"X {float(x):.1f} · Y {float(y):.1f}" if isinstance(x, (int, float)) and isinstance(y, (int, float)) else "—"


def parse_time(value) -> datetime | None:
    if not isinstance(value, str):
        return None
    try:
        moment = datetime.fromisoformat(value)
    except ValueError:
        return None
    return moment if moment.tzinfo else moment.replace(tzinfo=timezone.utc)


def until(moment: datetime | None) -> str:
    if moment is None:
        return "—"
    seconds = int((moment - datetime.now(timezone.utc)).total_seconds())
    if seconds <= 0:
        return "maintenant"
    days, rest = divmod(seconds, 86400)
    hours, rest = divmod(rest, 3600)
    if days:
        return f"dans {days} j {hours} h"
    if hours:
        return f"dans {hours} h {rest // 60:02d}"
    return f"dans {max(rest // 60, 1)} min"


DAYS = ("lun.", "mar.", "mer.", "jeu.", "ven.", "sam.", "dim.")


def local_short(moment: datetime | None) -> str:
    """"sam. 16:00" in the machine's local time (French day names on every system)."""
    if moment is None:
        return ""
    local = moment.astimezone()
    return f"{DAYS[local.weekday()]} {local:%H:%M}"


def row(cells, title, details=(), actions=(), sort=None) -> TRow:
    return TRow(list(cells), title, list(details), list(actions), list(sort) if sort is not None else [sortable(cell) for cell in cells])


def copy_action(label: str, text: str):
    return ("Copier les coordonnées", ("copy", text), "copy") if text and text != "—" else None


def first_line(reply) -> str:
    return reply.lines[0] if getattr(reply, "lines", None) else ""


def mode_of(reply, page_argv) -> str:
    argv = tuple(getattr(reply, "argv", ()) or page_argv or ("",))
    return argv[0] if argv else ""


# --------------------------------------------------------------------------- presenters


def checklist(reply) -> Presentation:
    rows = []
    items = [item for item in reply.data if isinstance(item, dict)]
    for item in items:
        state = str(item.get("etat") or "à vérifier")
        order, glyph, colour = STATES.get(state, (2, "?", "#7fd9e8"))
        moment = parse_time(item.get("reset"))
        deadline = until(moment) if moment else str(item.get("resetLocal") or "—").split(" (")[0]
        details = [f"État : {state}" + (f" · {item['fiabilite']}" if item.get("fiabilite") else "")]
        details += [f"{label} : {item[key]}" for key, label in (
            ("progression", "Où tu en es"), ("compteur", "Compteur"), ("resetLocal", "Remise à zéro"), ("gain", "Gain"),
            ("commentFaire", "Comment"), ("deblocage", "Déblocage"), ("eligibilite", "Éligibilité"), ("recompense", "Récompense"),
            ("lieu", "Lieu"), ("limite", "Limite")) if item.get(key)]
        if item.get("objectifs"):
            details.append("Objectifs : " + " · ".join(map(str, item["objectifs"])))
        name = str(item.get("nom") or "—")
        rows.append(row([Text(glyph, style=colour), name, str(item.get("progression") or ""), str(item.get("compteur") or ""), deadline],
                        name, details, fiche_actions("activite", str(item.get("cle") or "")),
                        [(0, order), sortable(name), sortable(item.get("progression")), sortable(item.get("compteur")),
                         (0, moment.timestamp()) if moment else (3, "")]))
    rows.sort(key=lambda item: item.sort[0])
    done = sum(item.get("etat") in {"fait", "en attente"} for item in items)
    counted = sum(item.get("etat") != "pas encore disponible" for item in items)
    summary = bar(done, counted, 16)
    summary.append(f"  {done}/{counted} faites ou en attente", style="bold")
    deadline = re.search(r"remise à zéro (.+?)(?:\s*·|\.?$)", first_line(reply))
    if deadline:
        summary.append("  ·  remise à zéro " + deadline.group(1).rstrip("."), style="#8d86a3")
    return Presentation("table", summary, [Table("activites", "Activités", ["", "Activité", "Où tu en es", "Compteur", "Échéance"], rows,
                                                 drop=(2, 3))])


def points(reply, page_argv) -> Presentation | None:
    data = reply.data if isinstance(reply.data, dict) else {}
    if data.get("efface"):
        return Presentation("text", Text("Marqueurs du guide effacés.", style="#8fe3a9"))
    if isinstance(data.get("carte"), dict):          # `chasse` answered by the plugin itself
        data = data["carte"]
    table = map_points(reply, data or None) if data else map_points(reply)
    if table is None:
        return None
    shown = len(table.rows)
    announced = re.search(r"(\d+)\s+point", first_line(reply))
    placed = data.get("places") if isinstance(data.get("places"), int) else (int(announced.group(1)) if announced else None)
    summary = Text()
    if placed is not None and placed != shown:
        summary.append(f"⚠ Le plugin annonce {placed} point(s), {shown} reçu(s) ici. ", style="bold #ff8f8f")
    elif reply.ok:
        summary.append(f"⌖ {shown} point(s) marqué(s) sur la carte du jeu · confirmé par le plugin", style="bold #8fe3a9")
    rows = []
    replace_argv = tuple(page_argv) if page_argv and page_argv[0] in {"carte", "chasse"} else ()
    for item in table.rows:
        name, zone, place = item.cells
        actions = [action for action in (copy_action("", f"{name} — {zone} ({place})"),) if action]
        if replace_argv:
            actions.append(("Marquer à nouveau ces points", replace_argv, "map"))
        actions.append(("Effacer les marqueurs du guide", ("carte", "efface"), "map"))
        rows.append(row([name, zone, place], name, [f"{name} — {zone} ({place})"], actions))
    tables = [Table("points", f"Points marqués ({shown})", ["Point", "Zone", "Coordonnées"], rows, drop=(1,))]
    elsewhere = [point for point in data.get("ailleurs") or [] if isinstance(point, dict)]
    if elsewhere:
        tables.append(Table("ailleurs", f"Sur d’autres cartes ({len(elsewhere)})", ["Point", "Zone", "Coordonnées"],
                            [row([str(point.get("nom") or "—"), str(point.get("zone") or "—"), coords(point)], str(point.get("nom") or "—"),
                                 [f"{point.get('nom')} — {point.get('zone')} ({coords(point)})"],
                                 [action for action in (copy_action("", coords(point)),) if action]) for point in elsewhere]))
    return Presentation("table", summary, tables)


def flight_summary(reply) -> Presentation:
    regions = [region for region in reply.data.get("regions") or [] if isinstance(region, dict)]
    by_expansion: dict[str, list[TRow]] = {}
    remaining = 0
    for region in regions:
        winds, quests = region.get("ventsTotal") or 0, region.get("quetesTotal") or 0
        if winds + quests == 0:
            continue
        unlocked = bool(region.get("volDebloque"))
        got = (region.get("ventsObtenus") or 0) + (region.get("quetesFaites") or 0)
        remaining += not unlocked
        zone = str(region.get("zone") or "—")
        actions = [("Vents et quêtes de vol de la zone", ("vol", zone), "open")]
        if not unlocked:
            actions.append(("Marquer les vents manquants", ("carte", "vents", zone), "map"))
        actions += [("Quêtes de la zone", ("zone", zone), "open"), ("Panoramas de la zone", ("exploration", zone), "open")]
        state = DONE if unlocked else TODO
        by_expansion.setdefault(str(region.get("extension") or "Autres"), []).append(row(
            [state, zone, f"{region.get('ventsObtenus', 0)}/{winds}", f"{region.get('quetesFaites', 0)}/{quests}",
             Text("vol débloqué", style="#8fe3a9") if unlocked else bar(got, winds + quests, 10)],
            zone, [f"Extension : {region.get('extension')}", f"Vents du terrain : {region.get('ventsObtenus', 0)}/{winds}",
                   f"Quêtes de vol : {region.get('quetesFaites', 0)}/{quests}", "Vol débloqué" if unlocked else "Vol pas encore débloqué"],
            actions, [(0, unlocked), sortable(zone), (0, region.get("ventsObtenus") or 0), (0, region.get("quetesFaites") or 0), (0, got / max(1, winds + quests))]))
    tables = []
    for expansion, rows in by_expansion.items():
        left = sum(1 for item in rows if item.cells[0] is TODO)
        tables.append(Table(normalize(expansion), f"{expansion} · {left} à débloquer" if left else f"{expansion} · complet ✓",
                            ["", "Zone", "Vents", "Quêtes", "Progression"], rows, drop=(3, 2)))
    # Open on the first expansion that still has zones to unlock.
    default = next((table.key for table in tables if "à débloquer" in table.title), tables[0].key if tables else "")
    summary = Text(f"Vol : {sum(len(table.rows) for table in tables) - remaining} zone(s) débloquée(s), {remaining} restante(s)", style="bold")
    summary.append("  ·  Entrée : vents de la zone", style="#8d86a3")
    return Presentation("table", summary, tables, default=default)


def flight_zone(reply) -> Presentation:
    data = reply.data
    zone = str(data.get("zone") or "")
    rows = []
    for wind in data.get("vents") or []:
        if not isinstance(wind, dict):
            continue
        got = bool(wind.get("obtenu"))
        place = coords(wind)
        actions = []
        if wind.get("quete"):
            actions.append(("Fiche de la quête", ("quete", str(wind["quete"])), "open"))
            if not got:
                actions.append(("Marquer le départ de la quête", ("carte", "quete", str(wind["quete"])), "map"))
        if not got:
            actions.append(("Marquer tous les vents manquants", ("carte", "vents", zone), "map"))
        if copy := copy_action("", place):
            actions.append(copy)
        name = str(wind.get("nom") or "—")
        rows.append(row([DONE if got else TODO, name, "quête" if wind.get("quete") else "terrain", place], name,
                        [f"{'Obtenu' if got else 'Manquant'} · {zone} ({place})"], actions,
                        [(0, got), sortable(name), sortable("quête" if wind.get("quete") else "terrain"), sortable(place)]))
    rows.sort(key=lambda item: item.sort[0])
    got = sum(item.cells[0] is DONE for item in rows)
    summary = Text("Vol débloqué ✓  " if data.get("volDebloque") else "", style="bold #8fe3a9")
    summary.append_text(bar(got, len(rows), 14))
    summary.append(f"  {got}/{len(rows)} · {zone} · {data.get('extension') or ''}", style="bold")
    return Presentation("table", summary, [Table("vents", "Vents et quêtes de vol", ["", "Élément", "Type", "Coordonnées"], rows, drop=(2,))])


def zone_quests(reply) -> Presentation:
    data = reply.data
    rows = []
    for quest in data.get("quetes") or []:
        if not isinstance(quest, dict) or not quest.get("id"):
            continue
        identifier, name, place = str(quest["id"]), str(quest.get("nom") or "—"), coords(quest)
        blue = quest.get("couleur") == "bleue"
        actions = [("Fiche de la quête", ("quete", identifier), "open"), ("Marquer le départ", ("carte", "quete", identifier), "map")]
        if copy := copy_action("", place):
            actions.append(copy)
        rows.append(row([Text("◆", style="#6fb6ff") if blue else Text("·", style="#8d86a3"), name, quest.get("niveau"),
                         str(quest.get("etat") or ""), place], name,
                        [f"{'Quête bleue (déblocage)' if blue else 'Quête'} · niveau {quest.get('niveau')}", f"État : {quest.get('etat')}",
                         f"Départ : {data.get('zone')} ({place})"], actions))
    summary = Text(first_line(reply), style="bold")
    return Presentation("table", summary, [Table("quetes", f"Quêtes · {data.get('zone')}", ["", "Quête", "Niv.", "État", "Départ"], rows,
                                                 drop=(4, 3))])


def journal(reply) -> Presentation:
    rows = []
    for quest in reply.data:
        if not isinstance(quest, dict) or not quest.get("id"):
            continue
        identifier, name = str(quest["id"]), str(quest.get("nom") or "—")
        goals = [str(goal) for goal in quest.get("objectifs") or []]
        rows.append(row([name, quest.get("etape"), str(quest.get("zone") or "—"), goals[0] if goals else ""], name,
                        [f"Étape {quest.get('etape')}", *(f"Objectif : {goal}" for goal in goals)],
                        [("Fiche de la quête", ("quete", identifier), "open"), ("Marquer la quête", ("carte", "quete", identifier), "map")]))
    summary = Text(first_line(reply) or f"{len(rows)} quête(s) en cours", style="bold")
    return Presentation("table", summary, [Table("journal", "Quêtes en cours", ["Quête", "Étape", "Zone", "Objectif"], rows, drop=(1, 2))])


NEWS_GLYPHS = {"maintenance": ("⚙", "#ffb27a"), "live": ("◉", "#ff8fc8"), "mogmog": ("✿", "#c7a6ff"), "evenement": ("❋", "#f6c96b"),
               "mise-a-jour": ("⬆", "#7fd9e8"), "incident": ("⚠", "#ff8f8f"), "boutique": ("¤", "#8d86a3"), "actualite": ("•", "#8d86a3")}


def news(reply, follows: dict | None = None) -> Presentation:
    """Official Lodestone news: ongoing, upcoming, maintenance and announcements, each with its source link."""
    data = reply.data
    follows = follows or {}
    tables = []
    for key, title, items in (("en-cours", "En cours", data.get("enCours")), ("a-venir", "À venir", data.get("aVenir")),
                              ("maintenances", "Maintenances", data.get("maintenances")), ("annonces", "Annonces", data.get("annonces")),
                              ("toutes", "Toutes les annonces", data.get("toutes"))):
        rows = []
        for item in items or []:
            if not isinstance(item, dict):
                continue
            glyph, colour = NEWS_GLYPHS.get(item.get("type"), ("•", "#8d86a3"))
            followed = item.get("id") in follows
            details = [f"Source : Lodestone officiel · publié le {str(item.get('publie') or '')[:10]}"]
            if item.get("dates"):
                details.append(f"Dates (texte officiel) : « {item['dates']} »")
            else:
                details.append("Aucune date dans l’annonce : rien n’est estimé.")
            details.append(str(item.get("quand") or ""))
            if item.get("resume"):
                details.append(str(item["resume"])[:500])
            actions = [("Ouvrir l’annonce officielle", ("web", str(item.get("lien") or "")), "web"),
                       ("Copier le lien", ("copy", str(item.get("lien") or "")), "copy"),
                       ("Ne plus suivre" if followed else "Suivre (accueil et rappels avant la fin)", ("follow", str(item.get("id"))), "follow")]
            if item.get("type") in {"evenement", "mogmog"}:
                actions.append(("Fêtes actives en jeu : quêtes et PNJ", ("evenements",), "open"))
            label = Text(glyph, style=colour)
            rows.append(row([label, ("★ " if followed else "") + str(item.get("titre") or "—"), str(item.get("quand") or "")],
                            str(item.get("titre") or "—"), details, actions,
                            [sortable(item.get("type")), sortable(item.get("titre")), sortable(item.get("debut") or item.get("fin") or "")]))
        if rows or key in {"en-cours", "a-venir"}:
            tables.append(Table(key, f"{title} ({len(rows)})", ["", "Annonce", "Quand"], rows, drop=(2,)))
    summary = Text(first_line(reply), style="bold")
    world = data.get("monde")
    if isinstance(world, dict):
        good = world.get("status") == "En ligne"
        summary.append(f"\n{world.get('name')} ({world.get('center')}) : ", style="#8d86a3")
        summary.append(str(world.get("status")), style="#8fe3a9" if good else "#ff8f8f")
    default = "en-cours" if data.get("enCours") else "a-venir"
    return Presentation("table", summary, tables, default=default)


def generic(replies) -> Presentation:
    """Any other answer: the sections found by cockpit_data (JSON first, text otherwise)."""
    tables = []
    for index, reply in enumerate(replies):
        for sub, section in enumerate(document(reply).sections):
            columns = list(section.columns)
            lowered = [normalize(column) for column in columns]
            progress = None
            if "total" in lowered:
                total = lowered.index("total")
                done = next((lowered.index(name) for name in ("obtenus", "termines", "debloques", "faites", "possedes") if name in lowered), None)
                progress = (done, total) if done is not None else None
            rows = []
            for item in section.rows:
                cells = [display(value) for value in item.cells]
                sort = [sortable(value) for value in item.cells]
                if progress:
                    done_value, total_value = item.cells[progress[0]], item.cells[progress[1]]
                    numeric = isinstance(done_value, (int, float)) and isinstance(total_value, (int, float)) and total_value
                    cells.append(bar(float(done_value), float(total_value), 10) if numeric else "")
                    sort.append((0, float(done_value) / float(total_value)) if numeric else (3, ""))
                actions = []
                if item.open:
                    actions.append((f"Ouvrir : {COMMANDS[item.open[0]].label}", tuple(item.open), "open"))
                if item.marker:
                    actions.append(("Marquer sur la carte du jeu", tuple(item.marker), "map"))
                details = list(item.details) or [f"{label} : {display(value)}" for label, value in zip(section.columns, item.cells)]
                rows.append(TRow(cells, display(item.cells[0]), details, actions, sort))
            title = section.title + (f" · {reply.command}" if len(replies) > 1 and reply.command else "")
            tables.append(Table(f"{index}:{sub}", f"{title} ({len(rows)})", columns + (["Progression"] if progress else []), rows))
    summary = Text(first_line(replies[0]) if replies else "", style="bold")
    return Presentation("table" if tables else "text", summary, tables)


def fiche_links(reply, page_argv) -> list[tuple[str, tuple[str, ...], str]]:
    """Related things and actions of a fiche: structured data first, else the ids found in the text."""
    if not reply.ok:
        return []
    mode = mode_of(reply, page_argv)
    data = reply.data if isinstance(reply.data, dict) else {}
    first = first_line(reply)
    found = IDENTIFIER.search(first)
    identifier = str(data.get("id") or "") or (found.group("id") if found else "")
    name = str(data.get("nom") or IDENTIFIER.sub("", first).split(" — ")[0].strip(" :"))
    links: list[tuple[str, tuple[str, ...], str]] = []
    seen = {tuple(page_argv)}

    def add(label, argv, kind="open"):
        if argv not in seen:
            seen.add(argv)
            links.append((label, argv, kind))

    departure = data.get("depart")
    if isinstance(departure, dict) and departure.get("x") is not None:
        add(f"Départ : {departure.get('pnj')} — {departure.get('zone')} ({coords(departure)})", ("carte", "quete", identifier), "map")
    for key, command, title in (("prerequis", "quete", "Prérequis"), ("suite", "quete", "Suite"),
                                ("objets", "objet", "Objet demandé"), ("recompenses", "objet", "Récompense"),
                                ("quetes", "quete", "Quête liée")):
        for item in data.get(key) or []:
            if isinstance(item, dict) and item.get("id"):
                state = f" · {item['etat']}" if item.get("etat") else ""
                owned = f" · possédé {item['possede']}" if item.get("possede") is not None else ""
                add(f"{title} : {item.get('nom', item['id'])}{state}{owned}", (command, str(item["id"])))
    for group in data.get("alternatives") or []:
        for item in group if isinstance(group, list) else []:
            if isinstance(item, dict) and item.get("id"):
                add(f"Alternative : {item.get('nom', item['id'])}" + (f" · {item['etat']}" if item.get("etat") else ""), ("quete", str(item["id"])))
    for vendor in data.get("vendeurs") or []:
        if isinstance(vendor, dict) and vendor.get("x") is not None:
            add(f"Vendeur : {vendor.get('pnj')} — {vendor.get('zone')} ({coords(vendor)})"
                + (f" · {display(vendor['prix'])} gils" if vendor.get("prix") else ""), ("copy", f"{vendor.get('pnj')} — {vendor.get('zone')} ({coords(vendor)})"), "copy")
    if not data:
        for reply_section in document(reply).sections:
            for item in reply_section.rows:
                if item.open and item.open[1:] != (identifier,):
                    add(f"{COMMANDS[item.open[0]].label} : {display(item.cells[0])}", tuple(item.open))
    if mode in {"quete", "objet"} and identifier:
        for label, argv, kind in fiche_actions(mode, identifier, name):
            add(label, argv, kind)
    return links


def present(page_argv, replies, claude: bool = False, raw: bool = False) -> Presentation:
    if claude and replies:
        # AI answer: clearly marked as such; the guide commands it quotes become links to verified fiches.
        try:
            from .tui import commands_in
        except ImportError:
            from tui import commands_in
        reply = replies[0]
        summary = Text("Réponse IA (Claude) — non vérifiée par le guide. Les liens ci-dessous ouvrent les données lues par le guide.",
                       style="bold #c7a6ff") if reply.ok else Text("Claude indisponible", style="bold #f6c96b")
        links = [(f"Vérifier dans le guide : {' '.join(argv)}", argv, "open") for argv in commands_in("\n".join(reply.lines))] if reply.ok else []
        return Presentation("fiche", summary, links=links)
    if not replies:
        return Presentation("text")
    reply = replies[0]
    mode = mode_of(reply, page_argv)
    if not reply.ok:
        text = " ".join(reply.lines).casefold()
        if any(word in text for word in ("indisponible", "aucune réponse", "plugin", "dalamud")):
            return Presentation("fiche", links=[("Diagnostic : vérifier le plugin et les sources", ("diagnostic",), "open")])
        return Presentation("text")
    if raw:
        return Presentation("text")
    if len(replies) == 1:
        data = reply.data
        if mode in CHECKLIST_MODES and isinstance(data, list) and data:
            return checklist(reply)
        if mode in {"carte", "chasse"} and (presentation := points(reply, page_argv)):
            return presentation
        if mode == "vol" and isinstance(data, dict) and "regions" in data:
            return flight_summary(reply)
        if mode == "vol" and isinstance(data, dict) and "vents" in data:
            return flight_zone(reply)
        if mode == "zone" and isinstance(data, dict) and "quetes" in data:
            return zone_quests(reply)
        if mode == "journal" and isinstance(data, list) and data:
            return journal(reply)
        if mode == "actualites" and isinstance(data, dict) and "toutes" in data:
            try:
                from . import lodestone
            except ImportError:
                import lodestone
            return news(reply, lodestone.followed())
        if mode in FICHE_MODES:
            return Presentation("fiche", links=fiche_links(reply, page_argv))
    presentation = generic(replies)
    if presentation.kind == "text" and len(replies) == 1:
        presentation.links = fiche_links(reply, page_argv)
        presentation.kind = "fiche" if presentation.links else "text"
    elif len(replies) > 1 and presentation.kind == "text":
        presentation.kind = "fiche"
    return presentation
