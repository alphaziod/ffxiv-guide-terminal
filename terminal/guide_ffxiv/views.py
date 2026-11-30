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
    from . import i18n
    from .commands import COMMANDS, fiche_actions, normalize
    from .cockpit_data import IDENTIFIER, document, map_points
except ImportError:  # run as a plain script
    import i18n
    from commands import COMMANDS, fiche_actions, normalize
    from cockpit_data import IDENTIFIER, document, map_points

_ = i18n._


def forms_pattern(*markers: str) -> str:
    """Regex alternation of every language's version of the French markers (longest first)."""
    words = [re.escape(form) for marker in markers for form in i18n.forms(marker)]
    return "|".join(sorted(dict.fromkeys(words), key=len, reverse=True))


def mentions(text: str, *markers: str) -> bool:
    """Does the text contain one of the French markers, in any language?"""
    return any(form in text for marker in markers for form in i18n.forms(marker))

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
        return _("Oui") if value else _("Non")
    if isinstance(value, int):
        return f"{value:,}".replace(",", " ")
    if isinstance(value, float):
        integer, _dot, decimals = f"{value:,.2f}".partition(".")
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
        return _("maintenant")
    days, rest = divmod(seconds, 86400)
    hours, rest = divmod(rest, 3600)
    if days:
        return _("dans {days} j {hours} h", days=days, hours=hours)
    if hours:
        return _("dans {hours} h {minutes:02d}", hours=hours, minutes=rest // 60)
    return _("dans {minutes} min", minutes=max(rest // 60, 1))


DAYS = ("lun.", "mar.", "mer.", "jeu.", "ven.", "sam.", "dim.")


def local_short(moment: datetime | None) -> str:
    """"sam. 16:00" in the machine's local time (French day names on every system)."""
    if moment is None:
        return ""
    local = moment.astimezone()
    return f"{_(DAYS[local.weekday()])} {local:%H:%M}"


def row(cells, title, details=(), actions=(), sort=None) -> TRow:
    return TRow(list(cells), title, list(details), list(actions), list(sort) if sort is not None else [sortable(cell) for cell in cells])


def copy_action(label: str, text: str):
    return (_("Copier les coordonnées"), ("copy", text), "copy") if text and text != "—" else None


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
        details = [_("État : {state}", state=_(state)) + (f" · {item['fiabilite']}" if item.get("fiabilite") else "")]
        details += [_("{label} : {value}", label=_(label), value=item[key]) for key, label in (
            ("progression", "Où tu en es"), ("compteur", "Compteur"), ("resetLocal", "Remise à zéro"), ("gain", "Gain"),
            ("commentFaire", "Comment"), ("deblocage", "Déblocage"), ("eligibilite", "Éligibilité"), ("recompense", "Récompense"),
            ("lieu", "Lieu"), ("limite", "Limite")) if item.get(key)]
        if item.get("objectifs"):
            details.append(_("Objectifs : {liste}", liste=" · ".join(map(str, item["objectifs"]))))
        name = str(item.get("nom") or "—")
        rows.append(row([Text(glyph, style=colour), name, str(item.get("progression") or ""), str(item.get("compteur") or ""), deadline],
                        name, details, fiche_actions("activite", str(item.get("cle") or "")),
                        [(0, order), sortable(name), sortable(item.get("progression")), sortable(item.get("compteur")),
                         (0, moment.timestamp()) if moment else (3, "")]))
    rows.sort(key=lambda item: item.sort[0])
    done = sum(item.get("etat") in {"fait", "en attente"} for item in items)
    counted = sum(item.get("etat") != "pas encore disponible" for item in items)
    summary = bar(done, counted, 16)
    summary.append(_("  {done}/{counted} faites ou en attente", done=done, counted=counted), style="bold")
    deadline = re.search(r"(?:" + forms_pattern("remise à zéro") + r") (.+?)(?:\s*·|\.?$)", first_line(reply))
    if deadline:
        summary.append(_("  ·  remise à zéro {quand}", quand=deadline.group(1).rstrip(".")), style="#8d86a3")
    return Presentation("table", summary, [Table("activites", _("Activités"), ["", _("Activité"), _("Où tu en es"), _("Compteur"), _("Échéance")], rows,
                                                 drop=(2, 3))])


def points(reply, page_argv) -> Presentation | None:
    data = reply.data if isinstance(reply.data, dict) else {}
    if data.get("efface"):
        return Presentation("text", Text(_("Marqueurs du guide effacés."), style="#8fe3a9"))
    if isinstance(data.get("carte"), dict):          # `chasse` answered by the plugin itself
        data = data["carte"]
    table = map_points(reply, data or None) if data else map_points(reply)
    if table is None:
        return None
    shown = len(table.rows)
    announced = re.search(r"(\d+)\s*(?:" + forms_pattern("point") + ")", first_line(reply))
    placed = data.get("places") if isinstance(data.get("places"), int) else (int(announced.group(1)) if announced else None)
    summary = Text()
    if placed is not None and placed != shown:
        summary.append(_("⚠ Le plugin annonce {annonces} point(s), {recus} reçu(s) ici. ", annonces=placed, recus=shown), style="bold #ff8f8f")
    elif reply.ok:
        summary.append(_("⌖ {n} point(s) marqué(s) sur la carte du jeu · confirmé par le plugin", n=shown), style="bold #8fe3a9")
    rows = []
    replace_argv = tuple(page_argv) if page_argv and page_argv[0] in {"carte", "chasse"} else ()
    natures = [point.get("nature") for point in data.get("points") or [] if isinstance(point, dict)]
    with_nature = any(natures) and len(natures) == len(table.rows)
    for position, item in enumerate(table.rows):
        name, zone, place = item.cells
        actions = [action for action in (copy_action("", f"{name} — {zone} ({place})"),) if action]
        if replace_argv:
            actions.append((_("Marquer à nouveau ces points"), replace_argv, "map"))
        actions.append((_("Effacer les marqueurs du guide"), ("carte", "efface"), "map"))
        cells, details = [name, zone, place], [f"{name} — {zone} ({place})"]
        if with_nature:
            nature = natures[position] or "—"
            cells.append(Text(_(nature), style="#8fe3a9" if nature == "observé" else "#8d86a3"))
            details.append(_("Point d’apparition possible : la cible n’y est pas forcément.") if nature == "possible"
                           else _("Position relevée par des joueurs (Allagan Tools) : pas une position en direct.") if nature == "observé" else "")
        rows.append(row(cells, name, details, actions))
    tables = [Table("points", _("Points marqués ({n})", n=shown), [_("Point"), _("Zone"), _("Coordonnées")] + ([_("Nature")] if with_nature else []),
                    rows, drop=(1,))]
    elsewhere = [point for point in data.get("ailleurs") or [] if isinstance(point, dict)]
    if elsewhere:
        tables.append(Table("ailleurs", _("Sur d’autres cartes ({n})", n=len(elsewhere)), [_("Point"), _("Zone"), _("Coordonnées")],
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
        actions = [(_("Vents et quêtes de vol de la zone"), ("vol", zone), "open")]
        if not unlocked:
            actions.append((_("Marquer les vents manquants"), ("carte", "vents", zone), "map"))
        actions += [(_("Quêtes de la zone"), ("zone", zone), "open"), (_("Panoramas de la zone"), ("exploration", zone), "open")]
        state = DONE if unlocked else TODO
        by_expansion.setdefault(str(region.get("extension") or _("Autres")), []).append(row(
            [state, zone, f"{region.get('ventsObtenus', 0)}/{winds}", f"{region.get('quetesFaites', 0)}/{quests}",
             Text(_("vol débloqué"), style="#8fe3a9") if unlocked else bar(got, winds + quests, 10)],
            zone, [_("Extension : {extension}", extension=region.get('extension')),
                   _("Vents du terrain : {obtenus}/{total}", obtenus=region.get('ventsObtenus', 0), total=winds),
                   _("Quêtes de vol : {faites}/{total}", faites=region.get('quetesFaites', 0), total=quests),
                   _("Vol débloqué") if unlocked else _("Vol pas encore débloqué")],
            actions, [(0, unlocked), sortable(zone), (0, region.get("ventsObtenus") or 0), (0, region.get("quetesFaites") or 0), (0, got / max(1, winds + quests))]))
    tables = []
    unfinished = set()
    for expansion, rows in by_expansion.items():
        left = sum(1 for item in rows if item.cells[0] is TODO)
        if left:
            unfinished.add(normalize(expansion))
        tables.append(Table(normalize(expansion), _("{extension} · {n} à débloquer", extension=expansion, n=left) if left
                            else _("{extension} · complet ✓", extension=expansion),
                            ["", _("Zone"), _("Vents"), _("Quêtes"), _("Progression")], rows, drop=(3, 2)))
    # Open on the first expansion that still has zones to unlock.
    default = next((table.key for table in tables if table.key in unfinished), tables[0].key if tables else "")
    summary = Text(_("Vol : {faites} zone(s) débloquée(s), {restantes} restante(s)",
                     faites=sum(len(table.rows) for table in tables) - remaining, restantes=remaining), style="bold")
    summary.append(_("  ·  Entrée : vents de la zone"), style="#8d86a3")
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
            actions.append((_("Fiche de la quête"), ("quete", str(wind["quete"])), "open"))
            if not got:
                actions.append((_("Marquer le départ de la quête"), ("carte", "quete", str(wind["quete"])), "map"))
        if not got:
            actions.append((_("Marquer tous les vents manquants"), ("carte", "vents", zone), "map"))
        if copy := copy_action("", place):
            actions.append(copy)
        name = str(wind.get("nom") or "—")
        kind = _("quête") if wind.get("quete") else _("terrain")
        rows.append(row([DONE if got else TODO, name, kind, place], name,
                        [_("Obtenu · {zone} ({place})", zone=zone, place=place) if got else _("Manquant · {zone} ({place})", zone=zone, place=place)], actions,
                        [(0, got), sortable(name), sortable(kind), sortable(place)]))
    rows.sort(key=lambda item: item.sort[0])
    got = sum(item.cells[0] is DONE for item in rows)
    summary = Text(_("Vol débloqué ✓  ") if data.get("volDebloque") else "", style="bold #8fe3a9")
    summary.append_text(bar(got, len(rows), 14))
    summary.append(_("  {got}/{total} · {zone} · {extension}", got=got, total=len(rows), zone=zone, extension=data.get('extension') or ''), style="bold")
    return Presentation("table", summary, [Table("vents", _("Vents et quêtes de vol"), ["", _("Élément"), _("Type"), _("Coordonnées")], rows, drop=(2,))])


def zone_quests(reply) -> Presentation:
    data = reply.data
    rows = []
    for quest in data.get("quetes") or []:
        if not isinstance(quest, dict) or not quest.get("id"):
            continue
        identifier, name, place = str(quest["id"]), str(quest.get("nom") or "—"), coords(quest)
        blue = quest.get("couleur") == "bleue"
        actions = [(_("Fiche de la quête"), ("quete", identifier), "open"), (_("Marquer le départ"), ("carte", "quete", identifier), "map")]
        if copy := copy_action("", place):
            actions.append(copy)
        rows.append(row([Text("◆", style="#6fb6ff") if blue else Text("·", style="#8d86a3"), name, quest.get("niveau"),
                         str(quest.get("etat") or ""), place], name,
                        [_("Quête bleue (déblocage) · niveau {niveau}", niveau=quest.get('niveau')) if blue else _("Quête · niveau {niveau}", niveau=quest.get('niveau')),
                         _("État : {state}", state=quest.get('etat')),
                         _("Départ : {zone} ({place})", zone=data.get('zone'), place=place)], actions))
    summary = Text(first_line(reply), style="bold")
    return Presentation("table", summary, [Table("quetes", _("Quêtes · {zone}", zone=data.get('zone')), ["", _("Quête"), _("Niv."), _("État"), _("Départ")], rows,
                                                 drop=(4, 3))])


def journal(reply) -> Presentation:
    rows = []
    for quest in reply.data:
        if not isinstance(quest, dict) or not quest.get("id"):
            continue
        identifier, name = str(quest["id"]), str(quest.get("nom") or "—")
        goals = [str(goal) for goal in quest.get("objectifs") or []]
        rows.append(row([name, quest.get("etape"), str(quest.get("zone") or "—"), goals[0] if goals else ""], name,
                        [_("Étape {etape}", etape=quest.get('etape')), *(_("Objectif : {objectif}", objectif=goal) for goal in goals)],
                        [(_("Fiche de la quête"), ("quete", identifier), "open"), (_("Marquer la quête"), ("carte", "quete", identifier), "map")]))
    summary = Text(first_line(reply) or _("{n} quête(s) en cours", n=len(rows)), style="bold")
    return Presentation("table", summary, [Table("journal", _("Quêtes en cours"), [_("Quête"), _("Étape"), _("Zone"), _("Objectif")], rows, drop=(1, 2))])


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
            details = [_("Source : Lodestone officiel · publié le {date}", date=str(item.get('publie') or '')[:10])]
            if item.get("dates"):
                details.append(_("Dates (texte officiel) : « {dates} »", dates=item['dates']))
            else:
                details.append(_("Aucune date dans l’annonce : rien n’est estimé."))
            details.append(str(item.get("quand") or ""))
            if item.get("resume"):
                details.append(str(item["resume"])[:500])
            actions = [(_("Ouvrir l’annonce officielle"), ("web", str(item.get("lien") or "")), "web"),
                       (_("Copier le lien"), ("copy", str(item.get("lien") or "")), "copy"),
                       (_("Ne plus suivre") if followed else _("Suivre (accueil et rappels avant la fin)"), ("follow", str(item.get("id"))), "follow")]
            if item.get("type") in {"evenement", "mogmog"}:
                actions.append((_("Fêtes actives en jeu : quêtes et PNJ"), ("evenements",), "open"))
            label = Text(glyph, style=colour)
            rows.append(row([label, ("★ " if followed else "") + str(item.get("titre") or "—"), str(item.get("quand") or "")],
                            str(item.get("titre") or "—"), details, actions,
                            [sortable(item.get("type")), sortable(item.get("titre")), sortable(item.get("debut") or item.get("fin") or "")]))
        if rows or key in {"en-cours", "a-venir"}:
            tables.append(Table(key, _("{titre} ({n})", titre=_(title), n=len(rows)), ["", _("Annonce"), _("Quand")], rows, drop=(2,)))
    summary = Text(first_line(reply), style="bold")
    world = data.get("monde")
    if isinstance(world, dict):
        good = world.get("status") == "En ligne"
        summary.append(_("\n{name} ({center}) : ", name=world.get('name'), center=world.get('center')), style="#8d86a3")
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
                              [_("Fête n° {n} · terminée · détecté", n=festival.get('evenement')) if done
                               else _("Fête n° {n} · à faire · détecté", n=festival.get('evenement'))],
                              [(_("Fiche de la quête"), ("quete", str(quest.get("id"))), "open"),
                               (_("Marquer le départ de la quête"), ("carte", "quete", str(quest.get("id"))), "map")],
                              [(0, 1 if done else 0), sortable(quest.get("nom"))]))
    official = []
    for item in reply.extra.get("officiels") or [] if hasattr(reply, "extra") else []:
        if not isinstance(item, dict):
            continue
        followed = item.get("id") in follows
        official.append(row([Text("❋", style="#f6c96b"), ("★ " if followed else "") + str(item.get("titre")), str(item.get("quand") or "")],
                            str(item.get("titre")),
                            [_("Source : Lodestone officiel (copie locale)"),
                             _("Dates (texte officiel) : « {dates} »", dates=item['dates']) if item.get("dates") else _("Aucune date dans l’annonce : rien n’est estimé."),
                             str(item.get("quand") or "")],
                            [(_("Ouvrir l’annonce officielle"), ("web", str(item.get("lien") or "")), "web"),
                             (_("Copier le lien"), ("copy", str(item.get("lien") or "")), "copy"),
                             (_("Ne plus suivre") if followed else _("Suivre (accueil et rappels avant la fin)"), ("follow", str(item.get("id"))), "follow"),
                             (_("Toutes les actualités"), ("actualites",), "open")]))
    tables = [Table("fetes", _("Fêtes en jeu ({n} quête(s))", n=len(quests)), ["", _("Quête")], quests),
              Table("officiels", _("Annonces officielles en cours ({n})", n=len(official)), ["", _("Événement"), _("Quand")], official, drop=(2,))]
    summary = Text(first_line(reply), style="bold")
    for line in reply.lines[1:]:
        if mentions(line, "dernière lecture"):
            summary.append("\n" + line, style="#8d86a3")
    return Presentation("table", summary, tables, default="fetes" if quests else "officiels")


def masked(quest: dict) -> bool:
    return ANTI_SPOILER and bool(quest.get("principaleNonTerminee"))


def quest_fiche(reply, page_argv) -> Presentation:
    """A quest at a glance: state, type, where it starts and ends, what it needs, gives and unlocks."""
    data = reply.data
    hidden = masked(data)
    name = _("Quête de l’épopée (masquée : anti-spoiler)") if hidden else str(data.get("nom") or "—")
    state = str(data.get("etat") or "")
    colour = ("#8fe3a9" if any(state.startswith(form) for form in i18n.forms("terminée"))
              else "#ff8f8f" if mentions(state, "bloquée") else "#f6c96b")
    body = Text(name, style="bold #e6e1f2")
    body.append(f"  [{_(state) if state else state}]\n", style=f"bold {colour}")
    body.append(" · ".join(part for part in (str(data.get("type") or ""), str(data.get("genre") or "") if not hidden else "",
                                             _("niveau {niveau}", niveau=data['niveau']) if data.get("niveau") else "", str(data.get("extension") or "")) if part) + "\n",
                style="#8d86a3")

    def place(label, where):
        if isinstance(where, dict) and where.get("pnj"):
            body.append("\n" + _("{label} : ", label=label), style="bold")
            body.append(f"{where.get('pnj')} — {where.get('zone')} ")
            body.append(f"({coords(where)})", style="#7fd9e8")
            aetherytes = [where.get("etherite"), where.get("etheriteSecondaire")]
            if any(aetherytes):
                body.append(_(" · éthérite {noms}", noms=" / ".join(item for item in aetherytes if item)), style="#8d86a3")
    place(_("Départ"), data.get("depart"))
    place(_("Fin"), data.get("destination"))
    for key, title in (("blocages", "Ce qui bloque"), ("objectifs", "Objectifs"), ("aVerifier", "À vérifier en jeu")):
        values = [str(item) for item in data.get(key) or [] if item]
        if values:
            body.append("\n\n" + _("{titre} :", titre=_(title)), style="bold #f6c96b" if key == "blocages" else "bold")
            for item in values[:8]:
                body.append(f"\n  • {item}")
    rewards = [item for item in data.get("recompenses") or [] if isinstance(item, dict)]
    extras = [_("{montant} gils", montant=display(data['gils'])) if data.get("gils") else ""]
    if rewards or any(extras):
        body.append("\n\n" + _("Récompenses :"), style="bold")
        for item in rewards[:8]:
            body.append(f"\n  • {item.get('nom')}" + (f" ×{item['quantite']}" if (item.get("quantite") or 1) > 1 else "")
                        + (_(" (au choix)") if item.get("optionnel") else ""))
        for extra in extras:
            if extra:
                body.append(f"\n  • {extra}")
    unlocks = [item for item in data.get("debloque") or [] if isinstance(item, dict)]
    if unlocks:
        body.append("\n\n" + _("Débloque :"), style="bold #8fe3a9")
        for item in unlocks[:8]:
            body.append(f"\n  • {item.get('nom')} ({item.get('type')})")
    if data.get("suiteTotal"):
        body.append("\n\n" + _("Suite : {n} quête(s) — voir les liens.", n=data['suiteTotal']), style="#8d86a3")
    links = fiche_links(reply, page_argv, mask=hidden)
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
                                                _("{montant} gils", montant=display(reward.get('gils'))) if reward.get("gils") else "") if part)
            actions = [(_("Marquer les cibles restantes"), ("chasse",), "map")]
            for vendor in (target.get("marchands") or bill.get("marchands") or [])[:3]:
                if isinstance(vendor, dict):
                    actions.append((_("Marchand : {pnj} — {zone} ({coords})", pnj=vendor.get('pnj'), zone=vendor.get('zone'), coords=coords(vendor)),
                                    ("copy", f"{vendor.get('pnj')} — {vendor.get('zone')} ({coords(vendor)})"), "copy"))
            if currency.get("id"):
                actions.append((_("Monnaie : {nom}", nom=currency.get('nom')), ("objet", str(currency["id"])), "open"))
            points = [point for point in target.get("points") or [] if isinstance(point, dict)]
            natures = {point.get("nature") for point in points}
            details = [_("Billet : {nom}", nom=bill.get('nom')),
                       _("{tues}/{requis} vaincue(s)", tues=target.get('tues'), requis=target.get('requis')),
                       _("Zone : {zone}", zone=target.get('zone')) + (_(" · ALÉA « {alea} »", alea=target['alea']) if target.get("alea") else ""),
                       _("Points : {n}", n=len(points)) + (_(" (apparitions possibles, pas une position en direct)") if natures == {"possible"} else "")]
            if gain:
                details.append(_("Récompense : {gain}", gain=gain))
            rows.append(row([DONE if done else TODO, str(target.get("nom") or "—"), f"{target.get('tues')}/{target.get('requis')}",
                             str(target.get("zone") or "—"), gain], str(target.get("nom") or "—"), details, actions))
    rows.sort(key=lambda item: item.cells[0] is DONE)
    summary = Text(first_line(reply), style="bold")
    return Presentation("table", summary, [Table("cibles", _("Cibles des contrats"), ["", _("Cible"), _("Vaincues"), _("Zone"), _("Récompense")], rows,
                                                 drop=(4, 3))])


def place_text(item: dict) -> str:
    where = " — ".join(part for part in (str(item.get("pnj") or ""), str(item.get("zone") or "")) if part)
    return where + (f" ({coords(item)})" if item.get("x") is not None else _(" (position inconnue dans les données)") if item.get("pnj") else "")


def costs_text(costs) -> str:
    return " + ".join(f"{cost.get('quantite')} {cost.get('nom')}" + (_(" (tu en as {n})", n=cost['possede']) if cost.get("possede") is not None else "")
                      for cost in costs or [] if isinstance(cost, dict))


def item_fiche(reply, page_argv) -> Presentation:
    """An item: what it is, what you own, how to get it (and what is missing), what it upgrades into, what uses it."""
    data = reply.data
    body = Text(str(data.get("nom") or "—"), style="bold #e6e1f2")
    facts = [str(data.get("rareteLibelle") or ""), str(data.get("categorie") or ""),
             _("niveau d’objet {niveau}", niveau=data['niveauObjet']) if data.get("niveauObjet") else "",
             _("niveau {niveau}", niveau=data['niveauRequis']) if data.get("niveauRequis") else "", str(data.get("jobs") or "")]
    body.append("\n" + " · ".join(part for part in facts if part), style="#8d86a3")
    # possedeTotal = bags + armoury + worn (+ currency container); "inventaire" alone is the bags.
    owned = data["possedeTotal"] if data.get("possedeTotal") is not None else data.get("inventaire")
    body.append("\n\n" + _("Tu possèdes : "), style="bold")
    body.append(f"{owned}" if owned is not None else _("non lu"), style="#8fe3a9" if owned else "")
    if data.get("repartition"):
        body.append(f" · {data['repartition']}", style="#8d86a3")
    stats = [stat for stat in data.get("stats") or [] if isinstance(stat, dict)]
    if stats:
        body.append("\n\n" + _("Statistiques :"), style="bold")
        for stat in stats[:12]:
            body.append(f"\n  {stat.get('nom'):<28} {stat.get('valeur')}" + (f"  (HQ {stat['valeurHq']})" if stat.get("valeurHq") else ""))
    materia = data.get("materia")
    if isinstance(materia, dict) and materia.get("emplacements") is not None:
        body.append("\n" + _("Matérias : {n} emplacement(s)", n=materia['emplacements']) + (_(" · surcharge possible") if materia.get("superieure") else ""))
    trade = data.get("commerce") or {}
    if trade:
        flags = [(_("vendable au tableau des ventes") if trade.get("vendableHdv") else _("pas au tableau des ventes")),
                 (_("échangeable") if trade.get("echangeable") else _("non échangeable")),
                 (_("revendu {prix} gils au PNJ", prix=display(trade.get('prixPnj'))) if trade.get("vendablePnj") else "")]
        body.append("\n" + _("Commerce : {liste}", liste=" · ".join(flag for flag in flags if flag)), style="#8d86a3")
    exchanges = [item for item in data.get("echanges") or [] if isinstance(item, dict)]
    if exchanges:
        body.append("\n\n" + _("S’obtient par échange ({n}) :", n=data.get('echangesTotal', len(exchanges))), style="bold")
        for item in exchanges[:6]:
            enough = item.get("assez")
            body.append("\n  " + ("✓ " if enough else "● " if enough is False else "· "), style="#8fe3a9" if enough else "#f6c96b")
            body.append(f"{costs_text(item.get('cout'))} — {place_text(item)}")
            missing = [cost for cost in item.get("manque") or [] if isinstance(cost, dict)]
            if missing:
                body.append("\n      " + _("il te manque : {liste}", liste=", ".join(f"{cost.get('quantite')} {cost.get('nom')}" for cost in missing)), style="#ff8fc8")
    upgrades = [item for item in data.get("ameliorations") or [] if isinstance(item, dict)]
    if upgrades:
        body.append("\n\n" + _("Améliorations ({n}) :", n=data.get('ameliorationsTotal', len(upgrades))), style="bold #8fe3a9")
        for item in upgrades[:6]:
            result = item.get("resultat") or {}
            body.append("\n  → " + _("{nom} (niveau d’objet {niveau}) : {couts} — {lieu}", nom=result.get('nom'), niveau=result.get('niveauObjet'),
                                                                   couts=costs_text(item.get('cout')), lieu=place_text(item)))
    uses = [item for item in data.get("utilisations") or [] if isinstance(item, dict)]
    if uses:
        body.append("\n\n" + _("Sert à fabriquer ({n}) :", n=data.get('utilisationsTotal', len(uses))), style="bold")
        for item in uses[:6]:
            body.append("\n  • " + _("{nom} ({metier} niv. {niveau})", nom=(item.get('resultat') or {}).get('nom'), metier=item.get('metier'), niveau=item.get('niveau')))
    sources = [item for item in data.get("sources") or [] if isinstance(item, dict)]
    if sources:
        body.append("\n\n" + _("Sources :"), style="bold")
        for item in sources[:10]:
            body.append(f"\n  • {item.get('texte')}")
    links = fiche_links(reply, page_argv)
    seen = {link[1] for link in links}
    for item in exchanges + upgrades:
        for cost in item.get("cout") or []:
            if isinstance(cost, dict) and cost.get("id") and str(cost["id"]) != "1" and ("objet", str(cost["id"])) not in seen \
                    and str(cost["id"]) != str(data.get("id")):
                seen.add(("objet", str(cost["id"])))
                links.append((_("Composant : {nom} — où l’obtenir", nom=cost.get('nom')), ("objet", str(cost["id"])), "open"))
    for item in upgrades:
        result = item.get("resultat") or {}
        if result.get("id") and ("objet", str(result["id"])) not in seen:
            seen.add(("objet", str(result["id"])))
            links.append((_("Version améliorée : {nom}", nom=result.get('nom')), ("objet", str(result["id"])), "open"))
    for item in uses[:6]:
        result = item.get("resultat") or {}
        if result.get("id") and ("objet", str(result["id"])) not in seen:
            seen.add(("objet", str(result["id"])))
            links.append((_("Recette : {nom}", nom=result.get('nom')), ("objet", str(result["id"])), "open"))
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
        summary.append(_("solde non lu") + (_(" · plafond {plafond}", plafond=display(cap)) if cap else ""), style="#8d86a3")
    if data.get("limiteHebdo"):
        summary.append(_("  ·  semaine {utilise}/{limite}", utilise=display(data.get('utiliseHebdo') or 0), limite=display(data['limiteHebdo'])), style="#f6c96b")
    trades = []
    for item in data.get("echanges") or []:
        if not isinstance(item, dict):
            continue
        thing = item.get("objet") or {}
        enough = item.get("assez")
        trades.append(row([DONE if enough else TODO if enough is False else Text("·", style="#8d86a3"), str(thing.get("nom")),
                           thing.get("niveauObjet") or "", item.get("prix")], str(thing.get("nom")),
                          [_("Prix : {prix} {monnaie}", prix=item.get('prix'), monnaie=data.get('nom')) + (_(" · tu as assez") if enough else _(" · pas assez") if enough is False else "")],
                          [(_("Fiche de l’objet"), ("objet", str(thing.get("id"))), "open")]))
    vendors = [row([str(item.get("pnj")), str(item.get("boutique") or ""), coords(item)], str(item.get("pnj")),
                   [place_text(item) + (_(" · saisonnier") if item.get("saisonnier") else "")],
                   [action for action in (copy_action("", place_text(item)) if item.get("x") is not None else None,) if action])
               for item in data.get("marchands") or [] if isinstance(item, dict)]
    tables = [Table("echanges", _("Échanges ({n})", n=data.get('echangesTotal', len(trades))), ["", _("Objet"), "iLvl", _("Prix")], trades, drop=(2,)),
              Table("marchands", _("Marchands ({n})", n=data.get('marchandsTotal', len(vendors))), ["PNJ", _("Boutique"), _("Coordonnées")], vendors, drop=(1,))]
    return Presentation("table", summary, tables)


def equipment(reply) -> Presentation:
    data = reply.data
    rows = []
    for piece in data.get("pieces") or []:
        if not isinstance(piece, dict):
            continue
        slots = f"{len(piece.get('materias') or [])}/{piece.get('emplacementsTotal') or 0}"
        upgrades = [item for item in piece.get("ameliorations") or [] if isinstance(item, dict)]
        actions = [(_("Fiche de la pièce"), ("objet", str(piece.get("id"))), "open")]
        actions += [(_("Amélioration : {nom}", nom=(item.get('resultat') or {}).get('nom')), ("objet", str((item.get("resultat") or {}).get("id"))), "open")
                    for item in upgrades if (item.get("resultat") or {}).get("id")]
        details = [_("{emplacement} · niveau d’objet {niveau}", emplacement=piece.get('emplacement'), niveau=piece.get('niveauObjet')) + (" · HQ" if piece.get("hq") else ""),
                   _("Matérias : {liste} · {n} libre(s)", liste=", ".join(piece.get("materias") or []) or _("aucune"), n=piece.get('emplacementsLibres', 0))]
        details += [_("Amélioration : {nom} — {couts}", nom=(item.get('resultat') or {}).get('nom'), couts=costs_text(item.get('cout'))) for item in upgrades]
        rows.append(row([str(piece.get("emplacement")), str(piece.get("nom")), piece.get("niveauObjet"), slots,
                         Text(_("{n} amélioration(s)", n=piece.get('ameliorationsTotal') or len(upgrades)), style="#8fe3a9") if upgrades else ""],
                        str(piece.get("nom")), details, actions))
    summary = Text(_("Niveau d’objet moyen : {niveau}", niveau=data.get('niveauObjetMoyen')), style="bold")
    summary.append(f"  ({data.get('fiabilite')} · {data.get('regle')})", style="#8d86a3")
    if data.get("niveauObjetJeu"):
        summary.append(_(" · le jeu affiche {niveau}", niveau=data['niveauObjetJeu']), style="#8d86a3")
    return Presentation("table", summary, [Table("pieces", _("Équipement porté"), [_("Emplacement"), _("Pièce"), "iLvl", _("Matérias"), _("Améliorable")], rows,
                                                 drop=(4, 3))])


RARITY = {1: "blanc", 2: "vert", 3: "bleu", 4: "violet", 7: "rose"}


def cleanup(reply) -> Presentation:
    """`nettoyage` (simulation): proposals with their reason, slots freed and gils, then what is kept and why.
    Every column sorts (value, rarity, copies); the plan is also coloured in the game's inventory windows."""
    data = reply.data
    totals = data.get("totaux") or {}
    tables = []
    kept = {str(ident) for ident in data.get("garder") or []}   # ids, not the translated "motif" text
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
            rarity = _(RARITY.get(item.get("rarete"), "—"))
            actions = [(_("Fiche de l’objet"), ("objet", ident), "open"), (_("Prix par monde"), ("prix", ident), "open")]
            if key != "proteges" or ident not in kept:
                actions.append((_("Toujours garder"), ("nettoyage", "garder", ident), "note"))
            if key in ("verifier", "marche", "recycler"):
                actions.append((_("Ajouter à la liste « vendre »"), ("nettoyage", "vendre", ident), "note"))
            actions.append((_("Retirer des listes"), ("nettoyage", "retirer", ident), "note"))
            details = [str(item.get("motif")), _("Emplacements : {liste}", liste=", ".join(map(str, item.get("emplacements") or [])))]
            if item.get("recyclage"):
                details.append(_("Recyclage possible : {x}", x=item['recyclage']))
            rows.append(row([name, rarity, item.get("doublons") if item.get("doublons") is not None else item.get("quantite"), item.get("places"),
                             display(value) if value is not None else "—", str(item.get("motif"))],
                            name, details, actions,
                            [sortable(name), sortable(item.get("rarete") or 0), sortable(item.get("doublons") or 0), sortable(item.get("places")),
                             sortable(value or 0), sortable(item.get("motif"))]))
        if rows or key in ("vendre", "verifier"):
            tables.append(Table(key, _("{titre} ({n})", titre=_(title), n=len(rows)),
                                [_("Objet"), _("Rareté"), _("Exemplaires"), _("Places"), _(value_label), _("Motif")], rows, drop=(5, 1, 2)))
    summary = Text(_("Simulation — rien n’est vendu. "), style="bold #f6c96b")
    summary.append(_("{places} place(s) libérée(s) · ≈ {gils} gils au PNJ", places=totals.get('placesLiberees', 0), gils=display(totals.get('gilsPnj', 0))), style="bold")
    if totals.get("sceaux"):
        summary.append(_("  ·  ≈ {sceaux} sceaux ({places} place(s))", sceaux=display(totals['sceaux']), places=totals.get('placesSceaux', 0)), style="#6fb6ff")
    if totals.get("placesAVerifier"):
        summary.append(_("  ·  à vérifier : {n} place(s)", n=totals['placesAVerifier']), style="#8d86a3")
    rules = data.get("regles") or {}
    summary.append("\n" + _("Règles : {liste} · profil {profil} · {prix}", liste=" · ".join(f"{name} {'✓' if on else '✗'}" for name, on in rules.items()),
                            profil=data.get('profil', 'normal'), prix=data.get('prix')), style="#8d86a3")
    if data.get("coiffeuse"):
        summary.append("\n" + str(data["coiffeuse"]), style="#8d86a3")
    summary.append("\n" + (_("En jeu : rouge = à virer (PNJ ou sceaux), jaune = à vérifier. ") if data.get("surbrillance") else _("Surbrillance en jeu coupée. "))
                   + _("La liste se met à jour toute seule après tes ventes. Vente : à faire toi-même (le plugin ne vend jamais)."), style="#8d86a3")
    colours = bool(data.get("surbrillance"))
    farm = data.get("profil") == "montures"
    buttons = [(_("Couleurs en jeu : {etat}", etat='ON' if colours else 'OFF'), ("nettoyage", "surbrillance", "non" if colours else "oui"), "note"),
               (_("Profil farm de montures : {etat}", etat='ON' if farm else 'OFF'), ("nettoyage", "profil", "normal" if farm else "montures"), "note")]
    return Presentation("table", summary, tables, default="vendre", buttons=buttons)


def signed(value) -> str:
    """« +1 240 » / « -300 » ; « — » quand la valeur manque (jamais un faux « +0 »)."""
    return f"{value:+,}".replace(",", " ") if isinstance(value, int) and not isinstance(value, bool) else "—"


def farm_donjon(reply) -> Presentation:
    """`farm` (mode farm d’un donjon) : objets obtenus depuis le départ, sceaux de livraison experte, bouton d’arrêt."""
    data = reply.data
    totals = data.get("totaux") or {}
    rows = []
    for item in data.get("objets") or []:
        if not isinstance(item, dict):
            continue
        name = str(item.get("nom")) + (" HQ" if item.get("hq") else "")
        target = {"sceaux": _("Livraison experte"), "vendre": _("PNJ")}.get(item.get("cible"), _("À vérifier"))
        actions = [(_("Fiche de l’objet"), ("objet", str(item.get("id"))), "open"), (_("Prix par monde"), ("prix", str(item.get("id"))), "open")]
        rows.append(row([name, item.get("quantite"), display(item.get("sceaux")) if item.get("sceaux") else "—",
                         display(item.get("gilsPnj")) if item.get("cible") == "vendre" else "—", target],
                        name, [_("Objet obtenu depuis le départ du farm. Rouge en jeu : à livrer ou à vendre.")], actions,
                        [sortable(name), sortable(item.get("quantite") or 0), sortable(item.get("sceaux") or 0),
                         sortable(item.get("gilsPnj") or 0), sortable(target)]))
    tables = [Table("objets", _("Objets obtenus ({n})", n=len(rows)), [_("Objet"), _("Qté"), _("Sceaux"), _("PNJ"), _("Cible")], rows, drop=(4, 3))]
    donjon = (data.get("donjon") or {}).get("nom") or "—"
    summary = Text(_("Farm : {donjon}", donjon=donjon), style="bold #f6c96b")
    if data.get("compteur") == "gils":
        earned = (data.get("gils") or {}).get("gagnes")
        summary.append(_("  ·  Gils {gils}  ·  {n} objet(s) ≈ {valeur} gils", gils=signed(earned), n=totals.get("objets", 0),
                         valeur=display(totals.get("valeur", 0))), style="bold #8fe3a9")
    else:
        summary.append(_("  ·  Sceaux gagnés {gagnes}  ·  encore à livrer : {n} pièce(s) ≈ {sceaux}", gagnes=signed(data.get("sceauxGagnes")),
                         n=totals.get("objetsSceaux", 0), sceaux=display(totals.get("sceaux", 0))), style="bold #6fb6ff")
    if totals.get("objetsPnj") and data.get("compteur") != "gils":
        summary.append(_("  ·  {n} à vendre au PNJ ≈ {gils} gils", n=totals["objetsPnj"], gils=display(totals.get("gilsPnj", 0))), style="#8d86a3")
    notes = [line for line in reply.lines[1:] if not line.startswith("  ") and not line.startswith("Obtenu")]
    if notes:
        summary.append("\n" + "\n".join(notes), style="#8d86a3")
    return Presentation("table", summary, tables, default="objets",
                        buttons=[(_("Arrêter le farm"), ("farmdonjon", "stop"), "note")])


def farm_menu(reply) -> Presentation:
    """`farmdonjon` sans farm en cours : tous les farms qu’on peut lancer, avec leurs étapes ; Entrée → « Démarrer ce farm »."""
    data = reply.data
    rows = []
    for plan in data.get("plans") or []:
        if not isinstance(plan, dict) or not plan.get("id") or plan.get("illimite") is False:
            continue   # le menu Farm ne montre que ce qui se farme en boucle (pas les activités quotidiennes / hebdomadaires)
        name = str(plan.get("nom") or plan["id"])
        counter = _("Sceaux") if plan.get("compteur") == "sceaux" else _("Gils")
        steps = [str(step) for step in plan.get("etapes") or []] or [_("Pas d’étapes pour ce farm.")]
        actions = [(_("Démarrer ce farm"), ("farmdonjon", str(plan["id"])), "open")]
        rows.append(row([name, counter, plan["id"]], name, steps, actions, [sortable(name), sortable(counter), sortable(plan["id"])]))
    tables = [Table("plans", _("Farms illimités ({n})", n=len(rows)), [_("Farm"), _("Compteur"), _("Id")], rows, drop=(2,))]
    summary = Text(_("Aucun farm en cours. Choisis un farm, Entrée, puis « Démarrer ce farm »."), style="bold #f6c96b")
    if data.get("arrete"):
        summary = Text(_("Farm arrêté. Choisis le suivant, Entrée, puis « Démarrer ce farm »."), style="bold #f6c96b")
    summary.append("\n" + _("Artisanat et récolte : la page « Farm de gils » propose les meilleures recettes et récoltes de tes métiers, chacune avec « Démarrer ce farm »."), style="#8d86a3")
    return Presentation("table", summary, tables, default="plans", buttons=[(_("Farm de gils : méthodes calculées"), ("farmgils",), "open")])


def farm_gils(reply) -> Presentation:
    """`farmgils` : une ligne par choix (la plus rentable / la plus simple / entre les deux) de chaque section, cliquable pour démarrer."""
    data = reply.data
    labels = (("rentable", _("La plus rentable")), ("simple", _("La plus simple")), ("entreLesDeux", _("Entre les deux")))
    sections = []
    if isinstance(data.get("sansMetier"), dict):
        sections.append((_("Sans métier"), data["sansMetier"]))
    for job in data.get("avecMetier") or []:
        if isinstance(job, dict) and isinstance(job.get("methodes"), dict):
            sections.append((_("{metier} niv. {niveau}", metier=job.get("metier"), niveau=job.get("niveau")), job["methodes"]))
    rows = []
    for section, picks in sections:
        for key, label in labels:
            choice = picks.get(key)
            if not isinstance(choice, dict) or not choice.get("activer"):
                continue
            name = str(choice.get("nom"))
            per_hour = choice.get("gilsParHeure") or 0
            steps = [str(step) for step in choice.get("etapes") or []]
            details = [_("Pour aller vite :")] + [f"  {i}. {step}" for i, step in enumerate(steps, 1)] if steps else [_("Pas d’étapes.")]
            actions = [(_("Démarrer ce farm"), ("farmdonjon", str(choice["activer"])), "open")]
            rows.append(row([section, label, name, display(per_hour) if per_hour else _("non chiffré"), f"{min(10, choice.get('effort') or 0)}/10"],
                            name, details, actions,
                            [sortable(section), sortable(label), sortable(name), sortable(per_hour), sortable(choice.get("effort") or 0)]))
    tables = [Table("methodes", _("Méthodes ({n})", n=len(rows)), [_("Section"), _("Choix"), _("Méthode"), _("Gils/h"), _("Effort")], rows, drop=(4, 0))]
    summary = Text(_("Farm de gils : 3 choix par section. Entrée sur une ligne → étapes et « Démarrer ce farm » (compteur Gils dans la barre du bas)."), style="bold #8fe3a9")
    locked = data.get("bloquees") or []
    if locked:
        summary.append("\n" + _("Pas encore disponibles : {liste}", liste=" ; ".join(str(x) for x in locked[:6])), style="#8d86a3")
    return Presentation("table", summary, tables, default="methodes")


def mission_fiche(reply) -> Presentation:
    """A duty: who can go (size, NPC support), how to unlock it, what it gives, with each value's source."""
    data = reply.data
    body = Text(str(data.get("nom") or "—"), style="bold #e6e1f2")
    body.append(f"\n{data.get('type') or ''} · {data.get('extension') or ''} · " + _("niveau {niveau}", niveau=data.get('niveau'))
                + (" · " + _("niveau d’objet {niveau}", niveau=data['niveauObjet']) if data.get("niveauObjet") else ""), style="#8d86a3")
    size = data.get("taille") or {}
    if size.get("total"):
        roles = ", ".join(part for part in (_("{n} tank", n=size['tanks']) if size.get("tanks") else "", _("{n} soigneur", n=size['soigneurs'])
                                            if size.get("soigneurs") else "", f"{size['dps']} DPS" if size.get("dps") else "") if part)
        body.append("\n\n" + _("Groupe : {n} joueur(s)", n=size['total']) + (f" ({roles})" if roles else ""), style="bold")
    support = data.get("renforts")
    if support:
        who = {"compagnons": _("les compagnons de mission (Écho)"), "renforts": _("les renforts de mission (PNJ)")}.get(data.get("renfortsMode"), _("des PNJ"))
        body.append("\n" + _("Jouable avec {qui}", qui=who))
    else:
        body.append("\n" + _("Pas de renforts PNJ : groupe de joueurs ou outil de mission."))
    for key, label in (("debloque", "Débloquée"), ("termine", "Terminée")):
        value = data.get(key)
        body.append("\n" + _("{label} : {valeur}", label=_(label), valeur=_("oui") if value else _("non") if value is False else _("non lu")),
                    style="#8fe3a9" if value else "#f6c96b" if value is False else "#8d86a3")
    unlock = data.get("deblocage")
    body.append("\n\n" + _("Déblocage : "), style="bold")
    if isinstance(unlock, dict) and unlock.get("quete"):
        body.append(_("quête « {nom} »", nom=unlock['quete'].get('nom')) + (f" — {unlock.get('pnj')}, {unlock.get('zone')} ({coords(unlock)})" if unlock.get("pnj") else ""))
    else:
        body.append(str(data.get("deblocageRaison") or _("non disponible")), style="#8d86a3")
    rewards = data.get("recompenses") or {}
    body.append("\n" + _("Récompenses : "), style="bold")
    if rewards.get("disponible"):
        for key, label in (("montures", "Montures"), ("mascottes", "Mini-familiers"), ("orchestrions", "Orchestrions")):
            names = [str(item.get("nom") if isinstance(item, dict) else item) for item in rewards.get(key) or []]
            if names:
                body.append("\n  • " + _("{label} : {liste}", label=_(label), liste=', '.join(names[:6])))
        gear = rewards.get("equipement") or {}
        if gear.get("nombre"):
            body.append("\n  • " + _("Équipement : {n} objet(s), niveau d’objet {min}–{max}", n=gear['nombre'], min=gear.get('niveauObjetMin'), max=gear.get('niveauObjetMax')))
        body.append("\n  " + _("(source : {source})", source=rewards.get('source')), style="#8d86a3")
    else:
        body.append(str(rewards.get("raison") or _("non disponible")), style="#8d86a3")
    if data.get("roulettes"):
        body.append("\n" + _("Roulettes : {liste}", liste=", ".join(map(str, data["roulettes"]))))
    links = []
    if isinstance(unlock, dict) and isinstance(unlock.get("quete"), dict) and unlock["quete"].get("id"):
        links.append((_("Quête de déblocage : {nom}", nom=unlock['quete'].get('nom')), ("quete", str(unlock["quete"]["id"])), "open"))
        links.append((_("Marquer le PNJ de la quête"), ("carte", "quete", str(unlock["quete"]["id"])), "map"))
    links.append((_("Butin par boss"), ("butin", str(data.get("nom"))), "open"))
    return Presentation("fiche", Text(), links=links, body=body)


def around(reply) -> Presentation:
    """Everything left in one zone, category by category (each with its own total, never one mixed percentage)."""
    data = reply.data
    zone = str(data.get("zone") or "")
    cats = data.get("categories") or {}
    rows = []

    def add(name, done, total, extra, details, actions):
        progress = bar(done, total, 10) if isinstance(done, int) and isinstance(total, int) and total else Text(_("non lu") if done is None else "—", style="#8d86a3")
        rows.append(row([name, f"{done if done is not None else '?'}/{total}" if total else "—", progress, extra], name, details, actions,
                        [sortable(name), sortable(total), (0, (done or 0) / total if total else 0), sortable(extra)]))

    quests = cats.get("quetes") or {}
    add(_("Quêtes"), quests.get("terminees"), quests.get("total"),
        _("{accessibles} accessibles · {bleues} bleues restantes", accessibles=quests.get('accessibles', 0), bleues=quests.get('bleuesRestantes', 0)),
        [_("Ensemble compté : {x}", x=quests.get('ensemble')),
         _("Bloquées : {bloquees} · en cours : {encours}", bloquees=quests.get('bloquees'), encours=quests.get('enCours'))],
        [(_("Quêtes de la zone"), ("zone", zone), "open"), (_("Quêtes bleues de la zone"), ("zone", zone, "--bleues"), "open")])
    winds = cats.get("vents")
    if isinstance(winds, dict):
        add(_("Vents éthérés"), winds.get("obtenus"), winds.get("total"), _("vol débloqué") if winds.get("volDebloque") else _("vol à débloquer"),
            [_("Ensemble compté : {x}", x=winds.get('ensemble'))],
            [(_("Vents et quêtes de vol"), ("vol", zone), "open"), (_("Marquer les vents manquants"), ("carte", "vents", zone), "map")])
    vistas = cats.get("panoramas") or {}
    add(_("Panoramas"), vistas.get("vus"), vistas.get("total"), "", [_("Carnet d’exploration")], [(_("Panoramas de la zone"), ("exploration", zone), "open"),
                                                                                                   (_("Marquer les panoramas manquants"), ("exploration", zone, "--carte"), "map")])
    fates = cats.get("alea") or {}
    rows.append(row([_("ALÉA"), str(fates.get("total") or 0), Text(_("progression non lue"), style="#8d86a3"), ""], _("ALÉA"),
                    [_("ALÉA de la zone : {noms}", noms=', '.join(map(str, (fates.get('noms') or [])[:12]))), _("Le jeu ne donne pas la progression des ALÉA partagés.")], []))
    marks = cats.get("marques") or {}
    rows.append(row([_("Marques de chasse"), f"B {marks.get('b', 0)} · A {marks.get('a', 0)} · S {marks.get('s', 0)}", Text(_("points possibles"), style="#8d86a3"), ""],
                    _("Marques de chasse"), [_("Points d’apparition possibles (un point peut servir à plusieurs rangs) : jamais une position en direct.")],
                    [(_("Mes contrats de chasse"), ("chasse", "--liste"), "open")]))
    tables = [Table("categories", _("{zone} · par catégorie", zone=zone), [_("Catégorie"), _("Fait"), _("Progression"), _("Détail")], rows, drop=(3,))]
    contents = [item for item in cats.get("contenus") or [] if isinstance(item, dict)]
    if contents:
        tables.append(Table("contenus", _("Contenus liés ({n})", n=len(contents)), ["", _("Mission")], [
            row([DONE if item.get("debloque") else TODO if item.get("debloque") is False else Text("?", style="#8d86a3"), str(item.get("nom"))],
                str(item.get("nom")), [_("Débloquée : {x}", x=item.get('debloque'))], [(_("Fiche de mission"), ("mission", str(item.get("id"))), "open")])
            for item in contents]))
    vendors = [item for item in cats.get("marchands") or [] if isinstance(item, dict)]
    if vendors:
        tables.append(Table("marchands", _("Marchands ({n})", n=len(vendors)), ["PNJ", _("Boutiques"), _("Coordonnées")], [
            row([str(item.get("pnj")), ", ".join(map(str, item.get("boutiques") or []))[:60], coords(item)], str(item.get("pnj")),
                [f"{item.get('pnj')} — {zone} ({coords(item)})" + (_(" · éthérite {noms}", noms=item['etherite']) if item.get("etherite") else "")],
                [(_("Copier les coordonnées"), ("copy", f"{item.get('pnj')} — {zone} ({coords(item)})"), "copy")]) for item in vendors]))
    summary = Text(f"{zone} · {data.get('region') or ''} · {data.get('extension') or ''}", style="bold")
    if data.get("nonSuivi"):
        summary.append("\n" + _("Non suivi : {liste}", liste=", ".join(map(str, data["nonSuivi"]))), style="#8d86a3")
    return Presentation("table", summary, tables)


def generic(replies) -> Presentation:
    """Any other answer: the sections found by cockpit_data (JSON first, text otherwise)."""
    tables = []
    for index, reply in enumerate(replies):
        for sub, section in enumerate(document(reply).sections):
            columns = list(section.columns)
            lowered = [normalize(column) for column in columns]
            progress = None
            total_names = ("total", normalize(_("Total")))
            if any(name in lowered for name in total_names):
                total = next(lowered.index(name) for name in total_names if name in lowered)
                done_names = ("obtenus", "termines", "debloques", "faites", "possedes",
                              *(normalize(_(label)) for label in ("Obtenus", "Terminés", "Débloqués")))
                done = next((lowered.index(name) for name in done_names if name in lowered), None)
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
                    actions.append((_("Ouvrir : {commande}", commande=COMMANDS[item.open[0]].label), tuple(item.open), "open"))
                if mode_of(reply, ()) == "monnaies" and item.open and item.open[0] == "objet":
                    actions.insert(0, (_("Fiche monnaie : marchands et échanges"), ("monnaie", item.open[1]), "open"))
                if _("Mission") in section.columns and "mission" in COMMANDS:
                    name = item.cells[section.columns.index(_("Mission"))]
                    if isinstance(name, str) and name not in ("", "—"):
                        actions.append((_("Fiche de mission"), ("mission", name), "open"))
                if item.marker:
                    actions.append((_("Marquer sur la carte du jeu"), tuple(item.marker), "map"))
                details = list(item.details) or [_("{label} : {value}", label=label, value=display(value)) for label, value in zip(section.columns, item.cells)]
                rows.append(TRow(cells, display(item.cells[0]), details, actions, sort))
            title = section.title + (f" · {reply.command}" if len(replies) > 1 and reply.command else "")
            tables.append(Table(f"{index}:{sub}", _("{titre} ({n})", titre=title, n=len(rows)), columns + ([_("Progression")] if progress else []), rows))
    summary = Text(first_line(replies[0]) if replies else "", style="bold")
    return Presentation("table" if tables else "text", summary, tables)


def fiche_links(reply, page_argv, mask: bool = False) -> list[tuple[str, tuple[str, ...], str]]:
    """Related things and actions of a fiche: structured data first, else the ids found in the text.
    With mask (anti-spoiler), the prerequisites and the sequel are listed without their names."""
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
        add(_("Départ : {pnj} — {zone} ({coords})", pnj=departure.get('pnj'), zone=departure.get('zone'), coords=coords(departure)), ("carte", "quete", identifier), "map")
    for key, command, title in (("prerequis", "quete", "Prérequis"), ("suite", "quete", "Suite"),
                                ("objets", "objet", "Objet demandé"), ("recompenses", "objet", "Récompense"),
                                ("quetes", "quete", "Quête liée")):
        for item in data.get(key) or []:
            if isinstance(item, dict) and item.get("id"):
                state = f" · {item['etat']}" if item.get("etat") else ""
                owned = _(" · possédé {n}", n=item['possede']) if item.get("possede") is not None else ""
                if mask and key in ("prerequis", "suite"):
                    add(_("{titre} : (masqué)", titre=_(title)), (command, str(item["id"])))
                else:
                    add(_("{titre} : {nom}", titre=_(title), nom=item.get('nom', item['id'])) + state + owned, (command, str(item["id"])))
    for group in data.get("alternatives") or []:
        for item in group if isinstance(group, list) else []:
            if isinstance(item, dict) and item.get("id"):
                add(_("Alternative : {nom}", nom=item.get('nom', item['id'])) + (f" · {item['etat']}" if item.get("etat") else ""), ("quete", str(item["id"])))
    for vendor in data.get("vendeurs") or []:
        if isinstance(vendor, dict) and vendor.get("x") is not None:
            add(_("Vendeur : {pnj} — {zone} ({coords})", pnj=vendor.get('pnj'), zone=vendor.get('zone'), coords=coords(vendor))
                + (_(" · {prix} gils", prix=display(vendor['prix'])) if vendor.get("prix") else ""), ("copy", f"{vendor.get('pnj')} — {vendor.get('zone')} ({coords(vendor)})"), "copy")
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
            summary = Text(_("Prompt pour ChatGPT — copié dans le presse-papiers. Colle-le dans ChatGPT ; rien n’a été envoyé d’ici."),
                           style="bold #8fe3a9")
            links = [(_("Copier le prompt"), ("copy", prompt), "copy")]
            # The guide pages joined to the prompt, to check them in the guide.
            for found in re.finditer(r"^### (?:Guide FFXIV|" + forms_pattern("Page ouverte dans le guide") + r") — ffxiv-guide (\S+(?: \S+)?)", prompt, re.M):
                argv = tuple(found.group(1).split())
                links.append((_("Ouvrir dans le guide : {argv}", argv=' '.join(argv)), argv, "open"))
            return Presentation("fiche", summary, links=links)
        summary = Text(_("Réponse IA (Claude) — non vérifiée par le guide. Les liens ci-dessous ouvrent les données lues par le guide."),
                       style="bold #c7a6ff") if reply.ok else Text(_("Claude indisponible"), style="bold #f6c96b")
        links = [(_("Vérifier dans le guide : {argv}", argv=' '.join(argv)), argv, "open") for argv in commands_in("\n".join(reply.lines))] if reply.ok else []
        return Presentation("fiche", summary, links=links)
    if not replies:
        return Presentation("text")
    reply = replies[0]
    mode = mode_of(reply, page_argv)
    if not reply.ok:
        text = " ".join(reply.lines).casefold()
        if mentions(text, "indisponible", "aucune réponse") or any(word in text for word in ("plugin", "dalamud")):
            return Presentation("fiche", links=[(_("Diagnostic : vérifier le plugin et les sources"), ("diagnostic",), "open")])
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
            rows = [row([str(item.get("nom")), item.get("voulu", 1)], str(item.get("nom")), [_("Objet #{id} · quantité voulue {n}", id=item.get('id'), n=item.get('voulu', 1))],
                        [(_("Fiche de l’objet (ce que tu possèdes, où l’obtenir)"), ("objet", str(item.get("id"))), "open"),
                         (_("Prix par monde"), ("prix", str(item.get("id"))), "open"), (_("Liquidité"), ("liquidite", str(item.get("id"))), "open"),
                         (_("Retirer de la liste"), ("liste", "retire", str(item.get("id"))), "note")])
                    for item in data["objets"] if isinstance(item, dict)]
            return Presentation("table", Text(first_line(reply), style="bold"), [Table("objets", _("Objets recherchés"), [_("Objet"), _("Voulu")], rows)])
        if mode == "objet" and isinstance(data, dict) and data.get("id"):
            return item_fiche(reply, page_argv)
        if mode == "monnaie" and isinstance(data, dict) and data.get("id"):
            return currency_fiche(reply)
        if mode == "equipement" and isinstance(data, dict) and "pieces" in data:
            return equipment(reply)
        if mode == "nettoyage" and isinstance(data, dict) and data.get("simulation"):
            return cleanup(reply)
        if mode == "farmdonjon" and isinstance(data, dict) and data.get("actif") and "objets" in data:
            return farm_donjon(reply)
        if mode == "farmdonjon" and isinstance(data, dict) and not data.get("actif") and "plans" in data:
            return farm_menu(reply)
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
    farm_data = replies[0].data if mode == "farmgils" and replies and isinstance(replies[0].data, dict) else None
    presentation = farm_gils(replies[0]) if farm_data and ("sansMetier" in farm_data or "avecMetier" in farm_data) else generic(replies)
    if mode == "farmgils":
        # Farm session: what it has brought so far, and one ON/OFF switch to start or stop it.
        tracking = getattr(reply, "extra", {}).get("suivi")
        presentation.buttons = [(_("Suivi des gains : {etat}", etat='ON' if tracking else 'OFF'), ("gainfarm", "arrete" if tracking else "demarre"), "note")]
        if tracking:
            head = Text(_("Depuis le début du suivi : {gain} gils", gain=f"{tracking['gain']:+,}".replace(",", " ")),
                        style="bold #8fe3a9" if tracking["gain"] >= 0 else "bold #ff8f8f")
            head.append(_(" · ≈ {n} gils/h", n=f"{tracking['parHeure']:,}".replace(",", " ")) if tracking.get("parHeure") is not None else _(" · rythme dans une minute"),
                        style="bold")
            head.append(_(" · {minutes} min · mis à jour toutes les 30 s (variation nette : tes achats comptent aussi)\n", minutes=int(tracking['minutes'])), style="#8d86a3")
            head.append_text(presentation.summary)
            presentation.summary = head
    if presentation.kind == "text" and len(replies) == 1:
        presentation.links = fiche_links(reply, page_argv)
        presentation.kind = "fiche" if presentation.links else "text"
    elif len(replies) > 1 and presentation.kind == "text":
        presentation.kind = "fiche"
    return presentation
