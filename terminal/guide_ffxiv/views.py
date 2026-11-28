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
    body: Text | None = None                    # composed fiche (else the guide's text lines are shown)
    buttons: list[tuple[str, tuple[str, ...], str]] = field(default_factory=list)   # page switches (ON/OFF), shown above the table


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
    natures = [point.get("nature") for point in data.get("points") or [] if isinstance(point, dict)]
    with_nature = any(natures) and len(natures) == len(table.rows)
    for position, item in enumerate(table.rows):
        name, zone, place = item.cells
        actions = [action for action in (copy_action("", f"{name} — {zone} ({place})"),) if action]
        if replace_argv:
            actions.append(("Marquer à nouveau ces points", replace_argv, "map"))
        actions.append(("Effacer les marqueurs du guide", ("carte", "efface"), "map"))
        cells, details = [name, zone, place], [f"{name} — {zone} ({place})"]
        if with_nature:
            nature = natures[position] or "—"
            cells.append(Text(nature, style="#8fe3a9" if nature == "observé" else "#8d86a3"))
            details.append("Point d’apparition possible : la cible n’y est pas forcément." if nature == "possible"
                           else "Position relevée par des joueurs (Allagan Tools) : pas une position en direct." if nature == "observé" else "")
        rows.append(row(cells, name, details, actions))
    tables = [Table("points", f"Points marqués ({shown})", ["Point", "Zone", "Coordonnées"] + (["Nature"] if with_nature else []),
                    rows, drop=(1,))]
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


def festivals(reply, follows: dict | None = None) -> Presentation:
    """`evenements`: the game's festivals with their quests, and the official running events (collaborations,
    campaigns), which the game does not know."""
    follows = follows or {}
    quests = []
    for festival in reply.data if isinstance(reply.data, list) else []:
        if not isinstance(festival, dict):
            continue
        for quest in festival.get("quetes") or []:
            if not isinstance(quest, dict):
                continue
            done = quest.get("terminee")
            quests.append(row([DONE if done else TODO, str(quest.get("nom"))], str(quest.get("nom")),
                              [f"Fête n° {festival.get('evenement')} · " + ("terminée" if done else "à faire") + " · détecté"],
                              [("Fiche de la quête", ("quete", str(quest.get("id"))), "open"),
                               ("Marquer le départ de la quête", ("carte", "quete", str(quest.get("id"))), "map")],
                              [(0, 1 if done else 0), sortable(quest.get("nom"))]))
    official = []
    for item in reply.extra.get("officiels") or [] if hasattr(reply, "extra") else []:
        if not isinstance(item, dict):
            continue
        followed = item.get("id") in follows
        official.append(row([Text("❋", style="#f6c96b"), ("★ " if followed else "") + str(item.get("titre")), str(item.get("quand") or "")],
                            str(item.get("titre")),
                            ["Source : Lodestone officiel (copie locale)",
                             f"Dates (texte officiel) : « {item['dates']} »" if item.get("dates") else "Aucune date dans l’annonce : rien n’est estimé.",
                             str(item.get("quand") or "")],
                            [("Ouvrir l’annonce officielle", ("web", str(item.get("lien") or "")), "web"),
                             ("Copier le lien", ("copy", str(item.get("lien") or "")), "copy"),
                             ("Ne plus suivre" if followed else "Suivre (accueil et rappels avant la fin)", ("follow", str(item.get("id"))), "follow"),
                             ("Toutes les actualités", ("actualites",), "open")]))
    tables = [Table("fetes", f"Fêtes en jeu ({len(quests)} quête(s))", ["", "Quête"], quests),
              Table("officiels", f"Annonces officielles en cours ({len(official)})", ["", "Événement", "Quand"], official, drop=(2,))]
    summary = Text(first_line(reply), style="bold")
    for line in reply.lines[1:]:
        if "dernière lecture" in line:
            summary.append("\n" + line, style="#8d86a3")
    return Presentation("table", summary, tables, default="fetes" if quests else "officiels")


def masked(quest: dict) -> bool:
    return ANTI_SPOILER and bool(quest.get("principaleNonTerminee"))


def quest_fiche(reply, page_argv) -> Presentation:
    """A quest at a glance: state, type, where it starts and ends, what it needs, gives and unlocks."""
    data = reply.data
    hidden = masked(data)
    name = "Quête de l’épopée (masquée : anti-spoiler)" if hidden else str(data.get("nom") or "—")
    state = str(data.get("etat") or "")
    colour = "#8fe3a9" if state.startswith("terminée") else "#ff8f8f" if "bloquée" in state else "#f6c96b"
    body = Text(name, style="bold #e6e1f2")
    body.append(f"  [{state}]\n", style=f"bold {colour}")
    body.append(" · ".join(part for part in (str(data.get("type") or ""), str(data.get("genre") or "") if not hidden else "",
                                             f"niveau {data['niveau']}" if data.get("niveau") else "", str(data.get("extension") or "")) if part) + "\n",
                style="#8d86a3")

    def place(label, where):
        if isinstance(where, dict) and where.get("pnj"):
            body.append(f"\n{label} : ", style="bold")
            body.append(f"{where.get('pnj')} — {where.get('zone')} ")
            body.append(f"({coords(where)})", style="#7fd9e8")
            aetherytes = [where.get("etherite"), where.get("etheriteSecondaire")]
            if any(aetherytes):
                body.append(" · éthérite " + " / ".join(item for item in aetherytes if item), style="#8d86a3")
    place("Départ", data.get("depart"))
    place("Fin", data.get("destination"))
    for key, title in (("blocages", "Ce qui bloque"), ("objectifs", "Objectifs"), ("aVerifier", "À vérifier en jeu")):
        values = [str(item) for item in data.get(key) or [] if item]
        if values:
            body.append(f"\n\n{title} :", style="bold #f6c96b" if key == "blocages" else "bold")
            for item in values[:8]:
                body.append(f"\n  • {item}")
    rewards = [item for item in data.get("recompenses") or [] if isinstance(item, dict)]
    extras = [f"{display(data['gils'])} gils" if data.get("gils") else ""]
    if rewards or any(extras):
        body.append("\n\nRécompenses :", style="bold")
        for item in rewards[:8]:
            body.append(f"\n  • {item.get('nom')}" + (f" ×{item['quantite']}" if (item.get("quantite") or 1) > 1 else "")
                        + (" (au choix)" if item.get("optionnel") else ""))
        for extra in extras:
            if extra:
                body.append(f"\n  • {extra}")
    unlocks = [item for item in data.get("debloque") or [] if isinstance(item, dict)]
    if unlocks:
        body.append("\n\nDébloque :", style="bold #8fe3a9")
        for item in unlocks[:8]:
            body.append(f"\n  • {item.get('nom')} ({item.get('type')})")
    if data.get("suiteTotal"):
        body.append(f"\n\nSuite : {data['suiteTotal']} quête(s) — voir les liens.", style="#8d86a3")
    links = fiche_links(reply, page_argv)
    if hidden:
        links = [(label if not label.startswith(("Suite :", "Prérequis :")) else label.split(" : ")[0] + " : (masqué)", argv, kind)
                 for label, argv, kind in links]
    return Presentation("fiche", Text(), links=links, body=body)


def hunt_bills(reply) -> Presentation:
    """Mark bills: targets left, rewards, currency and where to spend it."""
    data = reply.data
    rows = []
    for bill in data.get("billets") or []:
        if not isinstance(bill, dict):
            continue
        for target in bill.get("cibles") or []:
            if not isinstance(target, dict):
                continue
            done = (target.get("tues") or 0) >= (target.get("requis") or 1)
            reward = target.get("recompenses") or {}
            currency = target.get("monnaie") or bill.get("monnaie") or {}
            gain = " · ".join(part for part in (f"{display(reward.get('quantiteMonnaie'))} {currency.get('nom', '')}".strip()
                                                if reward.get("quantiteMonnaie") else "",
                                                f"{display(reward.get('gils'))} gils" if reward.get("gils") else "") if part)
            actions = [("Marquer les cibles restantes", ("chasse",), "map")]
            for vendor in (target.get("marchands") or bill.get("marchands") or [])[:3]:
                if isinstance(vendor, dict):
                    actions.append((f"Marchand : {vendor.get('pnj')} — {vendor.get('zone')} ({coords(vendor)})",
                                    ("copy", f"{vendor.get('pnj')} — {vendor.get('zone')} ({coords(vendor)})"), "copy"))
            if currency.get("id"):
                actions.append((f"Monnaie : {currency.get('nom')}", ("objet", str(currency["id"])), "open"))
            points = [point for point in target.get("points") or [] if isinstance(point, dict)]
            natures = {point.get("nature") for point in points}
            details = [f"Billet : {bill.get('nom')}", f"{target.get('tues')}/{target.get('requis')} vaincue(s)",
                       f"Zone : {target.get('zone')}" + (f" · ALÉA « {target['alea']} »" if target.get("alea") else ""),
                       f"Points : {len(points)}" + (" (apparitions possibles, pas une position en direct)" if natures == {"possible"} else "")]
            if gain:
                details.append(f"Récompense : {gain}")
            rows.append(row([DONE if done else TODO, str(target.get("nom") or "—"), f"{target.get('tues')}/{target.get('requis')}",
                             str(target.get("zone") or "—"), gain], str(target.get("nom") or "—"), details, actions))
    rows.sort(key=lambda item: item.cells[0] is DONE)
    summary = Text(first_line(reply), style="bold")
    return Presentation("table", summary, [Table("cibles", "Cibles des contrats", ["", "Cible", "Vaincues", "Zone", "Récompense"], rows,
                                                 drop=(4, 3))])


def place_text(item: dict) -> str:
    where = " — ".join(part for part in (str(item.get("pnj") or ""), str(item.get("zone") or "")) if part)
    return where + (f" ({coords(item)})" if item.get("x") is not None else " (position inconnue dans les données)" if item.get("pnj") else "")


def costs_text(costs) -> str:
    return " + ".join(f"{cost.get('quantite')} {cost.get('nom')}" + (f" (tu en as {cost['possede']})" if cost.get("possede") is not None else "")
                      for cost in costs or [] if isinstance(cost, dict))


def item_fiche(reply, page_argv) -> Presentation:
    """An item: what it is, what you own, how to get it (and what is missing), what it upgrades into, what uses it."""
    data = reply.data
    body = Text(str(data.get("nom") or "—"), style="bold #e6e1f2")
    facts = [str(data.get("rareteLibelle") or ""), str(data.get("categorie") or ""),
             f"niveau d’objet {data['niveauObjet']}" if data.get("niveauObjet") else "",
             f"niveau {data['niveauRequis']}" if data.get("niveauRequis") else "", str(data.get("jobs") or "")]
    body.append("\n" + " · ".join(part for part in facts if part), style="#8d86a3")
    # possedeTotal = bags + armoury + worn (+ currency container); "inventaire" alone is the bags.
    owned = data["possedeTotal"] if data.get("possedeTotal") is not None else data.get("inventaire")
    body.append("\n\nTu possèdes : ", style="bold")
    body.append(f"{owned}" if owned is not None else "non lu", style="#8fe3a9" if owned else "")
    if data.get("repartition"):
        body.append(f" · {data['repartition']}", style="#8d86a3")
    stats = [stat for stat in data.get("stats") or [] if isinstance(stat, dict)]
    if stats:
        body.append("\n\nStatistiques :", style="bold")
        for stat in stats[:12]:
            body.append(f"\n  {stat.get('nom'):<28} {stat.get('valeur')}" + (f"  (HQ {stat['valeurHq']})" if stat.get("valeurHq") else ""))
    materia = data.get("materia")
    if isinstance(materia, dict) and materia.get("emplacements") is not None:
        body.append(f"\nMatérias : {materia['emplacements']} emplacement(s)" + (" · surcharge possible" if materia.get("superieure") else ""))
    trade = data.get("commerce") or {}
    if trade:
        flags = [("vendable au tableau des ventes" if trade.get("vendableHdv") else "pas au tableau des ventes"),
                 ("échangeable" if trade.get("echangeable") else "non échangeable"),
                 (f"revendu {display(trade.get('prixPnj'))} gils au PNJ" if trade.get("vendablePnj") else "")]
        body.append("\nCommerce : " + " · ".join(flag for flag in flags if flag), style="#8d86a3")
    exchanges = [item for item in data.get("echanges") or [] if isinstance(item, dict)]
    if exchanges:
        body.append(f"\n\nS’obtient par échange ({data.get('echangesTotal', len(exchanges))}) :", style="bold")
        for item in exchanges[:6]:
            enough = item.get("assez")
            body.append("\n  " + ("✓ " if enough else "● " if enough is False else "· "), style="#8fe3a9" if enough else "#f6c96b")
            body.append(f"{costs_text(item.get('cout'))} — {place_text(item)}")
            missing = [cost for cost in item.get("manque") or [] if isinstance(cost, dict)]
            if missing:
                body.append("\n      il te manque : " + ", ".join(f"{cost.get('quantite')} {cost.get('nom')}" for cost in missing), style="#ff8fc8")
    upgrades = [item for item in data.get("ameliorations") or [] if isinstance(item, dict)]
    if upgrades:
        body.append(f"\n\nAméliorations ({data.get('ameliorationsTotal', len(upgrades))}) :", style="bold #8fe3a9")
        for item in upgrades[:6]:
            result = item.get("resultat") or {}
            body.append(f"\n  → {result.get('nom')} (niveau d’objet {result.get('niveauObjet')}) : {costs_text(item.get('cout'))} — {place_text(item)}")
    uses = [item for item in data.get("utilisations") or [] if isinstance(item, dict)]
    if uses:
        body.append(f"\n\nSert à fabriquer ({data.get('utilisationsTotal', len(uses))}) :", style="bold")
        for item in uses[:6]:
            body.append(f"\n  • {(item.get('resultat') or {}).get('nom')} ({item.get('metier')} niv. {item.get('niveau')})")
    sources = [item for item in data.get("sources") or [] if isinstance(item, dict)]
    if sources:
        body.append("\n\nSources :", style="bold")
        for item in sources[:10]:
            body.append(f"\n  • {item.get('texte')}")
    links = fiche_links(reply, page_argv)
    seen = {argv for _, argv, _ in links}
    for item in exchanges + upgrades:
        for cost in item.get("cout") or []:
            if isinstance(cost, dict) and cost.get("id") and str(cost["id"]) != "1" and ("objet", str(cost["id"])) not in seen \
                    and str(cost["id"]) != str(data.get("id")):
                seen.add(("objet", str(cost["id"])))
                links.append((f"Composant : {cost.get('nom')} — où l’obtenir", ("objet", str(cost["id"])), "open"))
    for item in upgrades:
        result = item.get("resultat") or {}
        if result.get("id") and ("objet", str(result["id"])) not in seen:
            seen.add(("objet", str(result["id"])))
            links.append((f"Version améliorée : {result.get('nom')}", ("objet", str(result["id"])), "open"))
    for item in uses[:6]:
        result = item.get("resultat") or {}
        if result.get("id") and ("objet", str(result["id"])) not in seen:
            seen.add(("objet", str(result["id"])))
            links.append((f"Recette : {result.get('nom')}", ("objet", str(result["id"])), "open"))
    return Presentation("fiche", Text(), links=links, body=body)


def currency_fiche(reply) -> Presentation:
    """A currency: balance against its cap, where to spend it, and what the balance already affords."""
    data = reply.data
    owned, cap = data.get("possede"), data.get("plafond")
    summary = Text(f"{data.get('nom')} : ", style="bold")
    if isinstance(owned, int) and cap:
        summary.append_text(bar(owned, cap, 16))
        summary.append(f"  {display(owned)}/{display(cap)}")
    else:
        summary.append("solde non lu" + (f" · plafond {display(cap)}" if cap else ""), style="#8d86a3")
    if data.get("limiteHebdo"):
        summary.append(f"  ·  semaine {display(data.get('utiliseHebdo') or 0)}/{display(data['limiteHebdo'])}", style="#f6c96b")
    trades = []
    for item in data.get("echanges") or []:
        if not isinstance(item, dict):
            continue
        thing = item.get("objet") or {}
        enough = item.get("assez")
        trades.append(row([DONE if enough else TODO if enough is False else Text("·", style="#8d86a3"), str(thing.get("nom")),
                           thing.get("niveauObjet") or "", item.get("prix")], str(thing.get("nom")),
                          [f"Prix : {item.get('prix')} {data.get('nom')}" + (f" · tu as assez" if enough else " · pas assez" if enough is False else "")],
                          [("Fiche de l’objet", ("objet", str(thing.get("id"))), "open")]))
    vendors = [row([str(item.get("pnj")), str(item.get("boutique") or ""), coords(item)], str(item.get("pnj")),
                   [place_text(item) + (" · saisonnier" if item.get("saisonnier") else "")],
                   [action for action in (copy_action("", place_text(item)) if item.get("x") is not None else None,) if action])
               for item in data.get("marchands") or [] if isinstance(item, dict)]
    tables = [Table("echanges", f"Échanges ({data.get('echangesTotal', len(trades))})", ["", "Objet", "iLvl", "Prix"], trades, drop=(2,)),
              Table("marchands", f"Marchands ({data.get('marchandsTotal', len(vendors))})", ["PNJ", "Boutique", "Coordonnées"], vendors, drop=(1,))]
    return Presentation("table", summary, tables)


def equipment(reply) -> Presentation:
    data = reply.data
    rows = []
    for piece in data.get("pieces") or []:
        if not isinstance(piece, dict):
            continue
        slots = f"{len(piece.get('materias') or [])}/{piece.get('emplacementsTotal') or 0}"
        upgrades = [item for item in piece.get("ameliorations") or [] if isinstance(item, dict)]
        actions = [("Fiche de la pièce", ("objet", str(piece.get("id"))), "open")]
        actions += [(f"Amélioration : {(item.get('resultat') or {}).get('nom')}", ("objet", str((item.get("resultat") or {}).get("id"))), "open")
                    for item in upgrades if (item.get("resultat") or {}).get("id")]
        details = [f"{piece.get('emplacement')} · niveau d’objet {piece.get('niveauObjet')}" + (" · HQ" if piece.get("hq") else ""),
                   "Matérias : " + (", ".join(piece.get("materias") or []) or "aucune") + f" · {piece.get('emplacementsLibres', 0)} libre(s)"]
        details += [f"Amélioration : {(item.get('resultat') or {}).get('nom')} — {costs_text(item.get('cout'))}" for item in upgrades]
        rows.append(row([str(piece.get("emplacement")), str(piece.get("nom")), piece.get("niveauObjet"), slots,
                         Text(f"{piece.get('ameliorationsTotal') or len(upgrades)} amélioration(s)", style="#8fe3a9") if upgrades else ""],
                        str(piece.get("nom")), details, actions))
    summary = Text(f"Niveau d’objet moyen : {data.get('niveauObjetMoyen')}", style="bold")
    summary.append(f"  ({data.get('fiabilite')} · {data.get('regle')})", style="#8d86a3")
    if data.get("niveauObjetJeu"):
        summary.append(f" · le jeu affiche {data['niveauObjetJeu']}", style="#8d86a3")
    return Presentation("table", summary, [Table("pieces", "Équipement porté", ["Emplacement", "Pièce", "iLvl", "Matérias", "Améliorable"], rows,
                                                 drop=(4, 3))])


RARITY = {1: "blanc", 2: "vert", 3: "bleu", 4: "violet", 7: "rose"}


def cleanup(reply) -> Presentation:
    """`nettoyage` (simulation): proposals with their reason, slots freed and gils, then what is kept and why.
    Every column sorts (value, rarity, copies); the plan is also coloured in the game's inventory windows."""
    data = reply.data
    totals = data.get("totaux") or {}
    tables = []
    for key, title, value_label in (("vendre", "À vendre au PNJ", "Gils PNJ"), ("sceaux", "Sceaux de grande compagnie", "Sceaux"),
                                    ("verifier", "À vérifier toi-même", "Gils PNJ"), ("recycler", "Recyclables", "Gils PNJ"),
                                    ("marche", "Garder pour le tableau des ventes", "Marché"), ("proteges", "Protégés", "Gils PNJ")):
        rows = []
        for item in data.get(key) or []:
            if not isinstance(item, dict):
                continue
            ident = str(item.get("id"))
            name = str(item.get("nom")) + (" HQ" if item.get("hq") else "")
            value = item.get("sceaux") if key == "sceaux" else item.get("gilsMarche") if key == "marche" else item.get("gilsPnj")
            rarity = RARITY.get(item.get("rarete"), "—")
            actions = [("Fiche de l’objet", ("objet", ident), "open"), ("Prix par monde", ("prix", ident), "open")]
            if key != "proteges" or "garder" not in str(item.get("motif")):
                actions.append(("Toujours garder", ("nettoyage", "garder", ident), "note"))
            if key in ("verifier", "marche", "recycler"):
                actions.append(("Ajouter à la liste « vendre »", ("nettoyage", "vendre", ident), "note"))
            actions.append(("Retirer des listes", ("nettoyage", "retirer", ident), "note"))
            details = [str(item.get("motif")), "Emplacements : " + ", ".join(map(str, item.get("emplacements") or []))]
            if item.get("recyclage"):
                details.append(f"Recyclage possible : {item['recyclage']}")
            rows.append(row([name, rarity, item.get("doublons") or item.get("quantite"), item.get("places"),
                             display(value) if value is not None else "—", str(item.get("motif"))],
                            name, details, actions,
                            [sortable(name), sortable(item.get("rarete") or 0), sortable(item.get("doublons") or 0), sortable(item.get("places")),
                             sortable(value or 0), sortable(item.get("motif"))]))
        if rows or key in ("vendre", "verifier"):
            tables.append(Table(key, f"{title} ({len(rows)})", ["Objet", "Rareté", "Exemplaires", "Places", value_label, "Motif"], rows, drop=(5, 1, 2)))
    summary = Text("Simulation — rien n’est vendu. ", style="bold #f6c96b")
    summary.append(f"{totals.get('placesLiberees', 0)} place(s) libérée(s) · ≈ {display(totals.get('gilsPnj', 0))} gils au PNJ", style="bold")
    if totals.get("sceaux"):
        summary.append(f"  ·  ≈ {display(totals['sceaux'])} sceaux ({totals.get('placesSceaux', 0)} place(s))", style="#6fb6ff")
    if totals.get("placesAVerifier"):
        summary.append(f"  ·  à vérifier : {totals['placesAVerifier']} place(s)", style="#8d86a3")
    rules = data.get("regles") or {}
    summary.append("\nRègles : " + " · ".join(f"{name} {'✓' if on else '✗'}" for name, on in rules.items())
                   + f" · profil {data.get('profil', 'normal')} · {data.get('prix')}", style="#8d86a3")
    if data.get("coiffeuse"):
        summary.append("\n" + str(data["coiffeuse"]), style="#8d86a3")
    summary.append("\n" + ("En jeu : rouge = à virer (PNJ ou sceaux), jaune = à vérifier. " if data.get("surbrillance") else "Surbrillance en jeu coupée. ")
                   + "La liste se met à jour toute seule après tes ventes. Vente : à faire toi-même (le plugin ne vend jamais).", style="#8d86a3")
    colours = bool(data.get("surbrillance"))
    farm = data.get("profil") == "montures"
    buttons = [(f"Couleurs en jeu : {'ON' if colours else 'OFF'}", ("nettoyage", "surbrillance", "non" if colours else "oui"), "note"),
               (f"Profil farm de montures : {'ON' if farm else 'OFF'}", ("nettoyage", "profil", "normal" if farm else "montures"), "note")]
    return Presentation("table", summary, tables, default="vendre", buttons=buttons)


def mission_fiche(reply) -> Presentation:
    """A duty: who can go (size, NPC support), how to unlock it, what it gives, with each value's source."""
    data = reply.data
    body = Text(str(data.get("nom") or "—"), style="bold #e6e1f2")
    body.append(f"\n{data.get('type') or ''} · {data.get('extension') or ''} · niveau {data.get('niveau')}"
                + (f" · niveau d’objet {data['niveauObjet']}" if data.get("niveauObjet") else ""), style="#8d86a3")
    size = data.get("taille") or {}
    if size.get("total"):
        roles = ", ".join(part for part in (f"{size['tanks']} tank" if size.get("tanks") else "", f"{size['soigneurs']} soigneur"
                                            if size.get("soigneurs") else "", f"{size['dps']} DPS" if size.get("dps") else "") if part)
        body.append(f"\n\nGroupe : {size['total']} joueur(s)" + (f" ({roles})" if roles else ""), style="bold")
    support = data.get("renforts")
    body.append("\nJouable avec " + ({"compagnons": "les compagnons de mission (Écho)", "renforts": "les renforts de mission (PNJ)"}
                                     .get(data.get("renfortsMode"), "des PNJ") if support else "") if support else
                "\nPas de renforts PNJ : groupe de joueurs ou outil de mission.")
    for key, label in (("debloque", "Débloquée"), ("termine", "Terminée")):
        value = data.get(key)
        body.append(f"\n{label} : " + ("oui" if value else "non" if value is False else "non lu"),
                    style="#8fe3a9" if value else "#f6c96b" if value is False else "#8d86a3")
    unlock = data.get("deblocage")
    body.append("\n\nDéblocage : ", style="bold")
    if isinstance(unlock, dict) and unlock.get("quete"):
        body.append(f"quête « {unlock['quete'].get('nom')} »" + (f" — {unlock.get('pnj')}, {unlock.get('zone')} ({coords(unlock)})" if unlock.get("pnj") else ""))
    else:
        body.append(str(data.get("deblocageRaison") or "non disponible"), style="#8d86a3")
    rewards = data.get("recompenses") or {}
    body.append("\nRécompenses : ", style="bold")
    if rewards.get("disponible"):
        for key, label in (("montures", "Montures"), ("mascottes", "Mini-familiers"), ("orchestrions", "Orchestrions")):
            names = [str(item.get("nom") if isinstance(item, dict) else item) for item in rewards.get(key) or []]
            if names:
                body.append(f"\n  • {label} : {', '.join(names[:6])}")
        gear = rewards.get("equipement") or {}
        if gear.get("nombre"):
            body.append(f"\n  • Équipement : {gear['nombre']} objet(s), niveau d’objet {gear.get('niveauObjetMin')}–{gear.get('niveauObjetMax')}")
        body.append(f"\n  (source : {rewards.get('source')})", style="#8d86a3")
    else:
        body.append(str(rewards.get("raison") or "non disponible"), style="#8d86a3")
    if data.get("roulettes"):
        body.append("\nRoulettes : " + ", ".join(map(str, data["roulettes"])))
    links = []
    if isinstance(unlock, dict) and isinstance(unlock.get("quete"), dict) and unlock["quete"].get("id"):
        links.append((f"Quête de déblocage : {unlock['quete'].get('nom')}", ("quete", str(unlock["quete"]["id"])), "open"))
        links.append(("Marquer le PNJ de la quête", ("carte", "quete", str(unlock["quete"]["id"])), "map"))
    links.append(("Butin par boss", ("butin", str(data.get("nom"))), "open"))
    return Presentation("fiche", Text(), links=links, body=body)


def around(reply) -> Presentation:
    """Everything left in one zone, category by category (each with its own total, never one mixed percentage)."""
    data = reply.data
    zone = str(data.get("zone") or "")
    cats = data.get("categories") or {}
    rows = []

    def add(name, done, total, extra, details, actions):
        progress = bar(done, total, 10) if isinstance(done, int) and isinstance(total, int) and total else Text("non lu" if done is None else "—", style="#8d86a3")
        rows.append(row([name, f"{done if done is not None else '?'}/{total}" if total else "—", progress, extra], name, details, actions,
                        [sortable(name), sortable(total), (0, (done or 0) / total if total else 0), sortable(extra)]))

    quests = cats.get("quetes") or {}
    add("Quêtes", quests.get("terminees"), quests.get("total"), f"{quests.get('accessibles', 0)} accessibles · {quests.get('bleuesRestantes', 0)} bleues restantes",
        [f"Ensemble compté : {quests.get('ensemble')}", f"Bloquées : {quests.get('bloquees')} · en cours : {quests.get('enCours')}"],
        [("Quêtes de la zone", ("zone", zone), "open"), ("Quêtes bleues de la zone", ("zone", zone, "--bleues"), "open")])
    winds = cats.get("vents")
    if isinstance(winds, dict):
        add("Vents éthérés", winds.get("obtenus"), winds.get("total"), "vol débloqué" if winds.get("volDebloque") else "vol à débloquer",
            [f"Ensemble compté : {winds.get('ensemble')}"], [("Vents et quêtes de vol", ("vol", zone), "open"), ("Marquer les vents manquants", ("carte", "vents", zone), "map")])
    vistas = cats.get("panoramas") or {}
    add("Panoramas", vistas.get("vus"), vistas.get("total"), "", ["Carnet d’exploration"], [("Panoramas de la zone", ("exploration", zone), "open"),
                                                                                           ("Marquer les panoramas manquants", ("exploration", zone, "--carte"), "map")])
    fates = cats.get("alea") or {}
    rows.append(row(["ALÉA", str(fates.get("total") or 0), Text("progression non lue", style="#8d86a3"), ""], "ALÉA",
                    [f"ALÉA de la zone : {', '.join(map(str, (fates.get('noms') or [])[:12]))}", "Le jeu ne donne pas la progression des ALÉA partagés."], []))
    marks = cats.get("marques") or {}
    rows.append(row(["Marques de chasse", f"B {marks.get('b', 0)} · A {marks.get('a', 0)} · S {marks.get('s', 0)}", Text("points possibles", style="#8d86a3"), ""],
                    "Marques de chasse", ["Points d’apparition possibles (un point peut servir à plusieurs rangs) : jamais une position en direct."],
                    [("Mes contrats de chasse", ("chasse", "--liste"), "open")]))
    tables = [Table("categories", f"{zone} · par catégorie", ["Catégorie", "Fait", "Progression", "Détail"], rows, drop=(3,))]
    contents = [item for item in cats.get("contenus") or [] if isinstance(item, dict)]
    if contents:
        tables.append(Table("contenus", f"Contenus liés ({len(contents)})", ["", "Mission"], [
            row([DONE if item.get("debloque") else TODO if item.get("debloque") is False else Text("?", style="#8d86a3"), str(item.get("nom"))],
                str(item.get("nom")), [f"Débloquée : {item.get('debloque')}"], [("Fiche de mission", ("mission", str(item.get("id"))), "open")])
            for item in contents]))
    vendors = [item for item in cats.get("marchands") or [] if isinstance(item, dict)]
    if vendors:
        tables.append(Table("marchands", f"Marchands ({len(vendors)})", ["PNJ", "Boutiques", "Coordonnées"], [
            row([str(item.get("pnj")), ", ".join(map(str, item.get("boutiques") or []))[:60], coords(item)], str(item.get("pnj")),
                [f"{item.get('pnj')} — {zone} ({coords(item)})" + (f" · éthérite {item['etherite']}" if item.get("etherite") else "")],
                [("Copier les coordonnées", ("copy", f"{item.get('pnj')} — {zone} ({coords(item)})"), "copy")]) for item in vendors]))
    summary = Text(f"{zone} · {data.get('region') or ''} · {data.get('extension') or ''}", style="bold")
    if data.get("nonSuivi"):
        summary.append("\nNon suivi : " + ", ".join(map(str, data["nonSuivi"])), style="#8d86a3")
    return Presentation("table", summary, tables)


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
                if mode_of(reply, ()) == "monnaies" and item.open and item.open[0] == "objet":
                    actions.insert(0, ("Fiche monnaie : marchands et échanges", ("monnaie", item.open[1]), "open"))
                if "Mission" in section.columns and "mission" in COMMANDS:
                    name = item.cells[section.columns.index("Mission")]
                    if isinstance(name, str) and name not in ("", "—"):
                        actions.append(("Fiche de mission", ("mission", name), "open"))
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
        prompt = getattr(reply, "extra", {}).get("prompt")
        if prompt:
            summary = Text("Prompt pour ChatGPT — copié dans le presse-papiers. Colle-le dans ChatGPT ; rien n’a été envoyé d’ici.",
                           style="bold #8fe3a9")
            links = [("Copier le prompt", ("copy", prompt), "copy")]
            # The guide pages joined to the prompt, to check them in the guide.
            for found in re.finditer(r"^### (?:Guide FFXIV|Page ouverte dans le guide) — ffxiv-guide (\S+(?: \S+)?)", prompt, re.M):
                argv = tuple(found.group(1).split())
                links.append((f"Ouvrir dans le guide : {' '.join(argv)}", argv, "open"))
            return Presentation("fiche", summary, links=links)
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
        if mode == "liste" and isinstance(data, dict) and "objets" in data:
            rows = [row([str(item.get("nom")), item.get("voulu", 1)], str(item.get("nom")), [f"Objet #{item.get('id')} · quantité voulue {item.get('voulu', 1)}"],
                        [("Fiche de l’objet (ce que tu possèdes, où l’obtenir)", ("objet", str(item.get("id"))), "open"),
                         ("Prix par monde", ("prix", str(item.get("id"))), "open"), ("Liquidité", ("liquidite", str(item.get("id"))), "open"),
                         ("Retirer de la liste", ("liste", "retire", str(item.get("id"))), "note")])
                    for item in data["objets"] if isinstance(item, dict)]
            return Presentation("table", Text(first_line(reply), style="bold"), [Table("objets", "Objets recherchés", ["Objet", "Voulu"], rows)])
        if mode == "objet" and isinstance(data, dict) and data.get("id"):
            return item_fiche(reply, page_argv)
        if mode == "monnaie" and isinstance(data, dict) and data.get("id"):
            return currency_fiche(reply)
        if mode == "equipement" and isinstance(data, dict) and "pieces" in data:
            return equipment(reply)
        if mode == "nettoyage" and isinstance(data, dict) and data.get("simulation"):
            return cleanup(reply)
        if mode == "mission" and isinstance(data, dict) and data.get("id"):
            return mission_fiche(reply)
        if mode == "autour" and isinstance(data, dict) and "categories" in data:
            return around(reply)
        if mode == "quete" and isinstance(data, dict) and data.get("id"):
            return quest_fiche(reply, page_argv)
        if mode == "chasse" and isinstance(data, dict) and "billets" in data and "--liste" in tuple(page_argv):
            return hunt_bills(reply)
        if mode == "evenements" and isinstance(data, list):
            try:
                from . import lodestone
            except ImportError:
                import lodestone
            return festivals(reply, lodestone.followed())
        if mode == "actualites" and isinstance(data, dict) and "toutes" in data:
            try:
                from . import lodestone
            except ImportError:
                import lodestone
            return news(reply, lodestone.followed())
        if mode in FICHE_MODES:
            return Presentation("fiche", links=fiche_links(reply, page_argv))
    presentation = generic(replies)
    if mode == "farmgils":
        # Farm session: what it has brought so far, and one ON/OFF switch to start or stop it.
        tracking = getattr(reply, "extra", {}).get("suivi")
        presentation.buttons = [(f"Suivi des gains : {'ON' if tracking else 'OFF'}", ("gainfarm", "arrete" if tracking else "demarre"), "note")]
        if tracking:
            head = Text(f"Depuis le début du suivi : {tracking['gain']:+,} gils".replace(",", " "), style="bold #8fe3a9" if tracking["gain"] >= 0 else "bold #ff8f8f")
            head.append(f" · ≈ {tracking['parHeure']:,} gils/h".replace(",", " ") if tracking.get("parHeure") is not None else " · rythme dans une minute",
                        style="bold")
            head.append(f" · {int(tracking['minutes'])} min · mis à jour toutes les 30 s (variation nette : tes achats comptent aussi)\n", style="#8d86a3")
            head.append_text(presentation.summary)
            presentation.summary = head
    if presentation.kind == "text" and len(replies) == 1:
        presentation.links = fiche_links(reply, page_argv)
        presentation.kind = "fiche" if presentation.links else "text"
    elif len(replies) > 1 and presentation.kind == "text":
        presentation.kind = "fiche"
    return presentation
