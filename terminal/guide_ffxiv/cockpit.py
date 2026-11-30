"""ff14 cockpit: a FFXIV companion for a second screen.

Layout (every widget is created once and only updated afterwards, so fast clicks can never mount
two widgets with the same id):

    top bar   ● connection · character · job · zone        [Rechercher] [✕ Marqueurs] [⟳]
    rail      spaces (Accueil, Activités, Quêtes…)  │  tabs of the space
                                                    │  ‹ › title · source · age        [☆] [Texte]
                                                    │  content: dashboard │ table + drawer │ fiche │ list │ settings
    prompt    command or question, always available

Commands, views, tabs and fiche actions all come from the shared registry (commands.py).
Plugin answers come from `tui.ask_guide` (the ffxiv-guide CLI), so JSON and Dalamud stay unchanged.
"""

from __future__ import annotations

import asyncio
import json
import os
import re
import time
from collections import OrderedDict
from dataclasses import dataclass, field, replace
from datetime import datetime, timedelta, timezone
from pathlib import Path
from tempfile import NamedTemporaryFile

from rich.text import Text
from textual import on, work
from textual.app import App, ComposeResult
from textual.binding import Binding
from textual.command import DiscoveryHit, Hit, Provider
from textual.containers import Grid, Horizontal, HorizontalScroll, Vertical, VerticalScroll
from textual.widgets import (Button, ContentSwitcher, DataTable, Footer, Input, LoadingIndicator, Markdown, OptionList,
                             Select, Static, Switch)
from textual.widgets.option_list import Option

try:
    from . import __version__, diagnostic, i18n, lodestone, paths, search, tui
    from .commands import (COMMANDS, SPACES, SPACE_BY_KEY, VIEW_BY_KEY, completions, fiche_actions, is_effect, needs_confirmation,
                           normalize, reload_argv, space_of, tab_label, view_for)
    from .cockpit_widgets import CommandForm, ConfirmCommand, Prompt, ResultTable
    from .views import NEWS_GLYPHS, STATES, Presentation, bar, display, document, local_short, parse_time, present, sortable, until
except ImportError:  # run as a plain script
    import diagnostic
    import i18n
    import lodestone
    import paths
    import search
    import tui
    from commands import (COMMANDS, SPACES, SPACE_BY_KEY, VIEW_BY_KEY, completions, fiche_actions, is_effect, needs_confirmation,
                          normalize, reload_argv, space_of, tab_label, view_for)
    from cockpit_widgets import CommandForm, ConfirmCommand, Prompt, ResultTable
    from views import NEWS_GLYPHS, STATES, Presentation, bar, display, document, local_short, parse_time, present, sortable, until
    __version__ = "1.0.0"

_ = i18n._

MAX_HISTORY = 80
MAX_CACHE = 64
CHECKLIST_MODES = {"quotidien", "hebdo", "priorites"}
THEMES = ("violet", "jade", "rose", "azur")
DEFAULT_SETTINGS = {"theme": "violet", "densite": "compacte", "raccourci_marqueurs": "f8", "actualisation_minutes": 3,
                    "anti_spoiler": False, "ascii": False, "accueil": None, "accueil_connus": None, "langue": None}
# Terminals without good Unicode: every glyph has a one-character ASCII twin (same width, styles kept).
ASCII = str.maketrans({"●": "*", "✓": "v", "⧗": "~", "◐": "o", "⊘": "x", "∞": "8", "█": "#", "░": ".", "⌖": "+", "★": "*",
                       "☆": "*", "❋": "*", "✿": "*", "◉": "@", "⚙": "%", "⬆": "^", "⚠": "!", "¤": "$", "⌂": "H", "✦": "Q",
                       "⚔": "C", "◆": "K", "☺": "P", "✧": "S", "◷": "T", "›": ">", "‹": "<", "⧉": "=", "✎": "/", "✕": "x",
                       "⟳": "R", "⌕": "?", "▲": "!", "▌": "|", "↑": "^", "↓": "v", "◇": "o", "·": "-", "…": "~"})


# --------------------------------------------------------------------------- small helpers


display_cell = display


def read_json_list(file: Path) -> list:
    try:
        values = json.loads(file.read_text(encoding="utf-8"))
        return values if isinstance(values, list) else []
    except (OSError, ValueError):
        return []


def write_json(file: Path, values) -> None:
    file.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with NamedTemporaryFile(mode="w", encoding="utf-8", dir=file.parent, prefix="." + file.stem, delete=False) as stream:
            temporary = Path(stream.name)
            json.dump(values, stream, ensure_ascii=False, indent=2)
        temporary.replace(file)
    finally:
        if temporary:
            temporary.unlink(missing_ok=True)


def favorites_file() -> Path:
    return paths.config_dir() / "favoris-tui.json"


def read_favorites() -> list[tuple[str, ...]]:
    return [tuple(entry) for entry in read_json_list(favorites_file())[:100]
            if isinstance(entry, list) and entry and all(isinstance(arg, str) for arg in entry) and entry[0] in COMMANDS]


def write_favorites(values) -> None:
    write_json(favorites_file(), [list(value) for value in values])


def settings() -> dict:
    return {**DEFAULT_SETTINGS, **{key: value for key, value in paths.settings().items() if key in DEFAULT_SETTINGS or key == "modele_ia"}}


command_text = tui.command_text


def theme_choices() -> list[tuple[str, str]]:
    """Accent colours, named in the current language (translated when shown, never at import)."""
    return [(_("Violet"), "violet"), (_("Jade"), "jade"), (_("Rose"), "rose"), (_("Azur"), "azur")]


def density_choices() -> list[tuple[str, str]]:
    return [(_("Compacte"), "compacte"), (_("Confortable"), "confort")]


def language_choices() -> list[tuple[str, str]]:
    return [(i18n.NAMES[code], code) for code in i18n.LANGUAGES]


def marker_count(line: str) -> int | None:
    """The number of points in the plugin's « Carte : … · N point(s) marqué(s)… » line, in any language."""
    for form in i18n.forms("Carte : {0} · {1} point(s) marqué(s). Le marqueur précédent est remplacé."):
        pattern = ".*?".join(r"(\d+)".join(re.escape(part) for part in piece.split("{1}")) for piece in form.split("{0}"))
        found = re.search(pattern, line)
        if found:
            return int(found.group(1))
    return None


# --------------------------------------------------------------------------- page model


@dataclass(eq=False)
class Page:
    """One screen of the cockpit, with everything needed to come back to it exactly as it was."""

    kind: str                       # dashboard | result | library | settings
    title: str
    argv: tuple[str, ...] = ()
    text: str = ""                  # sentence typed by the player (Claude or intents)
    library: str = ""               # help | history | favorites
    replies: list = field(default_factory=list)
    claude: bool = False
    context: list = field(default_factory=list)   # replies of the page open when the question was typed (for the prompt)
    loading: bool = False
    stamp: float = 0.0
    cached: bool = False
    link: object = None
    section: str = ""
    filter_text: str = ""
    sort_column: int | None = None
    reverse: bool = False
    cursor: int = 0
    scroll: float = 0.0
    detail: int | None = None
    raw: bool = False
    space: str = ""                 # space the page was opened from (for pages without their own tab)


# --------------------------------------------------------------------------- search provider


class GuideSearch(Provider):
    """Ctrl+K: commands, game names (static cache), favourites, recent pages and a quest/item fallback."""

    async def startup(self):
        if search.NAMES.available():
            await asyncio.to_thread(search.NAMES.load)

    def _open(self, argv):
        return lambda: self.app.open_command(tuple(argv))

    async def discover(self):
        app = self.app
        for argv in app.favorites[:6]:
            yield DiscoveryHit(Text("★ " + command_text(argv)), self._open(argv), help=_("Favori"))
        for space in SPACES[1:]:
            for key in space.tabs[:2]:
                view = VIEW_BY_KEY[key]
                yield DiscoveryHit(Text(f"{space.glyph} {view.label}"), self._open(view.argv), help=view.command.help)
        if not search.NAMES.available():
            yield DiscoveryHit(Text(_("Construire l’index des noms (recherche de quêtes, objets, montures…)")),
                               self._open(("cache", "construire")), help=_("cache construire · en arrière-plan"))

    async def search(self, query):
        hits = search.command_hits(query)
        for argv in self.app.favorites:
            if normalize(query) in normalize(command_text(argv)):
                hits.append(search.Hit(1.0, "★ " + command_text(argv), _("Favori"), argv))
        if search.NAMES.available():
            hits.extend(await asyncio.to_thread(search.NAMES.search, query))
        hits.extend(search.fallback_hits(query))
        for hit in sorted(hits, key=lambda item: -item.score)[:40]:
            label = Text(f"{hit.kind:<15}", style="#8d86a3") if hit.kind else Text()
            label.append(hit.label)
            yield Hit(hit.score, label, self._open(hit.argv), text=hit.label, help=hit.detail)


# --------------------------------------------------------------------------- dashboard cards


class Card(Vertical):
    """A dashboard tile: title, live body, opens its view on click."""

    def __init__(self, key: str, title: str, argv: tuple[str, ...], **kwargs):
        super().__init__(id=f"card-{key}", classes="card", **kwargs)
        self.key = key
        self.source_title = title
        self.argv = argv

    @property
    def heading(self) -> str:
        return _(self.source_title)

    def compose(self) -> ComposeResult:
        yield Static(Text(self.heading), classes="card-title")
        yield Static("", classes="card-body")

    def set_body(self, body, meta: str = "") -> None:
        title = Text(self.heading + ("  · " if meta else ""), style="bold")
        if meta:
            title.append(meta, style="#7d8aa3")
        self.query_one(".card-title", Static).update(title)
        self.query_one(".card-body", Static).update(body)

    def on_click(self) -> None:
        if self.key == "reprendre":
            self.app.resume()
        elif self.argv:
            self.app.open_command(self.argv)


DASHBOARD = (
    ("echeances", "Échéances", ("reset",)),
    ("jour", "Aujourd’hui", ("quotidien",)),
    ("semaine", "Cette semaine", ("hebdo",)),
    ("alertes", "Alertes", ("alertes",)),
    ("objectifs", "Objectifs", ("suivi",)),
    ("journal", "Quêtes en cours", ("journal",)),
    ("zone", "Zone actuelle · vol", ("vol", "ici")),
    ("evenements-ffxiv", "Événements FFXIV", ("actualites",)),
    ("agenda", "Agenda officiel", ("actualites",)),
    ("reprendre", "Reprendre", ()),
    ("portefeuille", "Portefeuille", ("monnaies",)),
    ("autour", "Autour de moi", ("autour", "ici")),
    ("equipement", "Équipement", ("equipement",)),
)
DASHBOARD_KEYS = [key for key, *__ in DASHBOARD]
DEFAULT_ORDER = ["reprendre", "echeances", "jour", "semaine", "evenements-ffxiv", "autour", "portefeuille", "equipement", "alertes", "objectifs",
                 "journal", "agenda"]
LOCAL_CARDS = {"evenements-ffxiv", "agenda", "reprendre"}  # not read from the plugin
# Pages worth resuming: fiches and progress views (not the dashboard, help or settings).
RESUMABLE = {"quete", "objet", "suite", "zone", "vol", "collection", "activite", "exploration", "peche", "mage-bleu", "triple-triade",
             "hauts-faits", "mirage", "reliques", "allies", "monnaie", "mission", "autour", "equipement", "prix", "vendeur"}


# --------------------------------------------------------------------------- the app


class Cockpit(App):
    TITLE = "ff14 · Guide FFXIV"
    COMMANDS = {GuideSearch}
    CSS = """
    $bg: #0f0d16; $panel: #17141f; $panel2: #1e1a29; $line: #2c2640; $text: #e6e1f2; $muted: #8d86a3;
    $accent: #b48cff; $accent2: #ff8fc8; $ok: #8fe3a9; $warn: #f6c96b; $bad: #ff8f8f;
    Screen { background: $bg; color: $text; }
    #topbar { height: 1; background: $panel2; }
    #brand { width: auto; padding: 0 1; color: $bg; background: $accent; text-style: bold; }
    #status { width: 1fr; padding: 0 1; color: $text; }
    #topbar Button { height: 1; min-width: 0; border: none; padding: 0 1; margin-left: 1; background: $line; color: $text; }
    #topbar Button:hover, #topbar Button:focus { background: $accent; color: $bg; }
    #clear-markers { background: #3a2233; color: #ffc2dc; text-style: bold; }
    #clear-markers.-busy { background: #2a2a2a; color: $muted; }
    #markers-info { display: none; background: #2a2440; color: #c7a6ff; }
    #markers-info.-on { display: block; }
    Screen.wide-fiche #fichepane { layout: horizontal; }
    Screen.wide-fiche #fiche-links { width: 50; height: 1fr; max-height: 100%; border-top: none; border-left: tall $line; }
    #banner { height: auto; max-height: 2; padding: 0 1; background: #3a2030; color: #ffd0d0; display: none; }
    #banner.-on { display: block; }
    #banner.-info { background: #1f2c3a; color: #cfe6ff; }
    #body { height: 1fr; }
    #rail { width: 17; height: 1fr; background: $panel; border: none; padding: 0; scrollbar-size: 0 0; }
    #rail > .option-list--option { padding: 0 1; }
    #rail > .option-list--option-highlighted { background: $line; color: $accent; text-style: bold; }
    #desk { width: 1fr; height: 1fr; }
    #tabbar { height: 1; background: $panel2; scrollbar-size: 0 0; }
    .tabs { width: auto; height: 1; }
    .tab { height: 1; min-width: 0; border: none; padding: 0 1; background: $panel2; color: $muted; }
    .tab:hover { color: $text; background: $line; }
    .tab.-active { color: $bg; background: $accent; text-style: bold; }
    #crumbs { height: 1; padding: 0 0; }
    #crumbs Button { height: 1; min-width: 0; border: none; padding: 0 1; background: $bg; color: $muted; }
    #crumbs Button:hover, #crumbs Button:focus { color: $accent; background: $panel2; }
    #crumbs Button:disabled { color: #3c3650; }
    #title { width: auto; padding: 0 1; text-style: bold; color: $text; }
    #meta { width: 1fr; color: $muted; padding: 0 1; }
    #crumbs #copy-page { color: $accent; text-style: bold; }
    #content { height: 1fr; }
    #dashboard { padding: 0 1; }
    #cards { grid-size: 3; grid-gutter: 0 1; height: auto; }
    .card { height: auto; min-height: 7; background: $panel; border-top: tall $accent; padding: 0 1; margin-bottom: 1; }
    .card:hover { background: $panel2; }
    .card-title { color: $accent; }
    .card-body { color: $text; }
    #favorites-card { height: auto; max-height: 10; background: $panel; border-top: tall $accent2; }
    #favorites { height: auto; max-height: 8; background: $panel; border: none; }
    #tablepane { height: 1fr; }
    #summary { height: auto; max-height: 2; padding: 0 1; color: $text; text-style: bold; }
    #tools { height: 1; }
    #page-buttons { height: auto; display: none; }
    .page-button { min-width: 24; height: 3; margin: 0 1 0 0; }
    #section { width: 30; height: 1; border: none; }
    #section > SelectCurrent { border: none; height: 1; padding: 0 1; background: $panel2; }
    #filter { width: 1fr; height: 1; border: none; padding: 0 1; background: $panel2; color: $text; }
    #filter:focus { background: $line; }
    #split { height: 1fr; }
    #rows { width: 1fr; height: 1fr; background: $bg; }
    #rows > .datatable--header { background: $panel2; color: $accent; text-style: bold; }
    #rows > .datatable--cursor { background: #3b2f5c; color: #ffffff; }
    #rows > .datatable--odd-row { background: #13111b; }
    #rows > .datatable--even-row { background: $bg; }
    #drawer { width: 44; height: 1fr; background: $panel; border-left: tall $line; padding: 0 1; display: none; }
    #drawer.-on { display: block; }
    #drawer-title { height: auto; color: $accent; text-style: bold; }
    #drawer-scroll { height: 1fr; }
    #drawer-body { height: auto; }
    #drawer-actions, #fiche-links { height: auto; max-height: 12; background: $panel; border: none; }
    #drawer-actions > .option-list--option-highlighted, #fiche-links > .option-list--option-highlighted { background: #3b2f5c; }
    #fichepane { height: 1fr; }
    #fiche-scroll { height: 1fr; padding: 0 1; }
    #fiche-text, #fiche-md { height: auto; }
    #fiche-links { border-top: tall $line; }
    #loadingpane { height: 1fr; align: center middle; }
    #loading-text { width: auto; color: $muted; }
    #library { height: 1fr; background: $bg; border: none; }
    #settings { padding: 1 2; }
    #settings .row { height: 3; }
    #settings .label { width: 34; padding: 1 1 0 0; color: $muted; }
    #settings Input, #settings Select { width: 30; }
    #settings-note { color: $muted; height: auto; margin-top: 1; }
    #modules-title { height: 1; margin-top: 1; }
    #set-modules { height: auto; max-height: 14; width: 60; background: $panel; }
    #prompt { height: 3; margin: 0 1; border: round $line; background: $bg; }
    #prompt:focus { border: round $accent; }
    Footer { background: $panel2; }
    Screen.narrow #rail { width: 4; }
    Screen.narrow #cards { grid-size: 2; }
    Screen.narrow #drawer { width: 34; }
    Screen.tiny #rail { display: none; }
    Screen.tiny #rail.-forced { display: block; width: 17; }
    Screen.tiny #cards { grid-size: 1; }
    Screen.tiny #split { layout: vertical; }
    Screen.tiny #drawer { width: 1fr; height: 45%; border-left: none; border-top: tall $line; }
    Screen.tiny #section { width: 18; }
    Screen.short Footer { display: none; }
    Screen.short #prompt { height: 1; border: none; background: $panel2; }
    Screen.confort .card { min-height: 9; padding: 1 2; }
    Screen.confort #rows { padding: 0 1; }
    Screen.theme-jade .tab.-active, Screen.theme-jade #brand { background: #57d6b0; }
    Screen.theme-jade .card { border-top: tall #57d6b0; }
    Screen.theme-jade .card-title, Screen.theme-jade #rows > .datatable--header, Screen.theme-jade #drawer-title { color: #57d6b0; }
    Screen.theme-rose .tab.-active, Screen.theme-rose #brand { background: #ff8fc8; }
    Screen.theme-rose .card { border-top: tall #ff8fc8; }
    Screen.theme-rose .card-title, Screen.theme-rose #rows > .datatable--header, Screen.theme-rose #drawer-title { color: #ff8fc8; }
    Screen.theme-azur .tab.-active, Screen.theme-azur #brand { background: #6fb6ff; }
    Screen.theme-azur .card { border-top: tall #6fb6ff; }
    Screen.theme-azur .card-title, Screen.theme-azur #rows > .datatable--header, Screen.theme-azur #drawer-title { color: #6fb6ff; }
    """
    BINDINGS = [
        Binding("ctrl+k", "search", "Rechercher", priority=True),
        Binding("alt+left", "back", "Retour", priority=True),
        Binding("alt+right", "forward", "Avancer", show=False, priority=True),
        Binding("escape", "escape", "Fermer", show=False),
        Binding("f5", "refresh", "Actualiser"),
        Binding("f2", "drawer", "Fiche", show=False),
        Binding("ctrl+d", "favorite", "Favori", show=False, priority=True),
        Binding("ctrl+y", "copy_page", "Copier la page", show=False, priority=True),
        Binding("ctrl+f", "filter", "Filtrer", show=False, priority=True),
        Binding("ctrl+s", "sort", "Trier", show=False, priority=True),
        Binding("ctrl+b", "rail", "Menu", show=False, priority=True),
        Binding("f6", "prompt", "Saisie", show=False, priority=True),
        Binding("f1", "help", "Aide"),
        Binding("ctrl+h", "history", "Historique", show=False, priority=True),
        Binding("ctrl+l", "clear_history", "Effacer l’historique", show=False),
        *(Binding(f"alt+{number}", f"tab({number - 1})", show=False, priority=True) for number in range(1, 10)),
        Binding("ctrl+q", "quit", "Quitter"),
    ]

    def __init__(self):
        super().__init__()
        self.options = settings()
        self.page = Page("dashboard", _("Tableau de bord"))
        self.back_stack: list[Page] = []
        self.forward_stack: list[Page] = []
        self.history: list[Page] = []
        self.space_last: dict[str, Page] = {}
        self.favorites = read_favorites()
        self.use_claude = tui.assistant_mode() == "claude"
        self.request_lock = asyncio.Lock()
        self.session_cache: OrderedDict[tuple, tuple] = OrderedDict()
        self.home: dict[str, tuple] = {}            # dashboard card → (reply, stamp)
        self.home_loading = False
        self.link = None
        self.identity: dict = {}
        self.stale_dll = False
        self.profile = None
        self.profile_loading = False
        self.profile_checked = float("-inf")  # never checked (not 0: monotonic time starts at boot)
        self.character = None
        self.rows: list[TRow] = []                  # rows shown in the table (after filter and sort)
        self.presentation_cache: tuple | None = None  # (page, replies id, raw) → Presentation
        self.pres: Presentation = Presentation("text")
        self.drawer_actions: dict[str, tuple] = {}
        self.fiche_actions: dict[str, tuple] = {}
        self.library_actions: dict[str, object] = {}
        self.clearing_markers = False
        self.marker_binding = ""
        self.size_class = ""
        self.closing = False
        self.timers = []
        self.news_reply = None
        self.news_loading = False
        self.last_markers: dict | None = None

    # ----------------------------------------------------------------- layout

    def texts(self) -> dict[str, str]:
        """Every fixed text of the window in the current language (compose and apply_texts both read it)."""
        return {
            "status": _("Vérification de Dalamud…"),
            "tip-search": _("Quêtes, objets, montures, commandes · Ctrl+K"),
            "tip-markers-info": _("Points posés par le guide pendant cette session : les revoir, rouvrir leur carte"),
            "tip-refresh": _("Actualiser · F5"),
            "tip-back": _("Retour · Alt+←"),
            "tip-forward": _("Avancer · Alt+→"),
            "tip-pin": _("Favori · Ctrl+D"),
            "copy-page": "⧉ " + _("Copier"),
            "tip-copy-page": _("Copier la commande et toutes les données de la page · Ctrl+Y"),
            "tip-raw": _("Réponse brute du guide"),
            "favorites-title": _("Favoris et récents"),
            "section": _("Section"),
            "filter": _("Filtrer · Ctrl+F"),
            "lbl-claude": _("Questions libres avec Claude (sinon : prompt ChatGPT à copier)"),
            "lbl-theme": _("Couleur d’accent"),
            "lbl-density": _("Densité"),
            "lbl-language": _("Langue"),
            "lbl-key": _("Touche « Effacer les marqueurs »"),
            "lbl-refresh": _("Actualisation de l’accueil (minutes)"),
            "lbl-spoiler": _("Anti-spoiler (masquer l’épopée non terminée)"),
            "lbl-ascii": _("Mode ASCII (terminal sans symboles)"),
            "modules-title": _("Modules de l’accueil · Entrée : afficher/masquer · Alt+↑/↓ : déplacer"),
            "save-settings": _("Enregistrer"),
        }

    def compose(self) -> ComposeResult:
        t = self.texts()
        with Horizontal(id="topbar"):
            yield Static("◆ ff14", id="brand")
            yield Static(t["status"], id="status")
            yield Button("⌕ " + _("Rechercher"), id="search", tooltip=t["tip-search"])
            yield Button("⌖", id="markers-info", tooltip=t["tip-markers-info"])
            yield Button(self.marker_label(130), id="clear-markers", tooltip=self.marker_tip())
            yield Button("⟳", id="refresh", tooltip=t["tip-refresh"])
        yield Static("", id="banner")
        with Horizontal(id="body"):
            yield OptionList(*(Option(f"{space.glyph}  {space.label}", id=space.key) for space in SPACES), id="rail")
            with Vertical(id="desk"):
                with HorizontalScroll(id="tabbar"):
                    for space in SPACES:
                        with Horizontal(classes="tabs", id=f"tabs-{space.key}"):
                            for index, key in enumerate(space.tabs):
                                yield Button(tab_label(key), name=key, classes="tab", tooltip=self.tab_tip(key, index))
                with Horizontal(id="crumbs"):
                    yield Button("‹", id="back", tooltip=t["tip-back"])
                    yield Button("›", id="forward", tooltip=t["tip-forward"])
                    yield Static("", id="title")
                    # Page actions right after the title, where the eye already is (at the far right they went unseen).
                    yield Button("☆", id="pin", tooltip=t["tip-pin"])
                    yield Button(t["copy-page"], id="copy-page", tooltip=t["tip-copy-page"])
                    yield Button(_("Texte"), id="raw", tooltip=t["tip-raw"])
                    yield Static("", id="meta")
                with Horizontal(id="page-buttons"):
                    for index in range(3):
                        yield Button("", id=f"pbtn-{index}", classes="page-button")
                with ContentSwitcher(id="content", initial="dashboard"):
                    with VerticalScroll(id="dashboard"):
                        with Grid(id="cards"):
                            for key, title, argv in DASHBOARD:
                                yield Card(key, title, argv)
                        with Vertical(id="favorites-card", classes="card"):
                            yield Static(Text(t["favorites-title"], style="bold"), classes="card-title", id="favorites-title")
                            yield OptionList(id="favorites")
                    with Vertical(id="tablepane"):
                        yield Static("", id="summary")
                        with Horizontal(id="tools"):
                            yield Select([], id="section", prompt=t["section"], allow_blank=True)
                            yield Input(placeholder=t["filter"], id="filter")
                        with Horizontal(id="split"):
                            yield ResultTable(id="rows", zebra_stripes=True, cursor_type="row")
                            with Vertical(id="drawer"):
                                yield Static("", id="drawer-title")
                                with VerticalScroll(id="drawer-scroll"):
                                    yield Static("", id="drawer-body")
                                yield OptionList(id="drawer-actions")
                    with Vertical(id="fichepane"):
                        with VerticalScroll(id="fiche-scroll"):
                            yield Static("", id="fiche-text")
                            yield Markdown("", id="fiche-md")
                        yield OptionList(id="fiche-links")
                    with Vertical(id="loadingpane"):
                        yield LoadingIndicator()
                        yield Static("", id="loading-text")
                    yield OptionList(id="library")
                    with VerticalScroll(id="settings"):
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-claude"], classes="label", id="lbl-claude")
                            yield Switch(value=False, id="set-claude")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-theme"], classes="label", id="lbl-theme")
                            yield Select(theme_choices(), id="set-theme", allow_blank=False,
                                         value=self.options["theme"] if self.options["theme"] in THEMES else "violet")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-density"], classes="label", id="lbl-density")
                            yield Select(density_choices(), id="set-density", allow_blank=False,
                                         value="confort" if self.options["densite"] == "confort" else "compacte")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-language"], classes="label", id="lbl-language")
                            yield Select(language_choices(), id="set-language", allow_blank=False, value=self.language_value())
                            yield Static("", id="set-language-note")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-key"], classes="label", id="lbl-key")
                            yield Input(str(self.options["raccourci_marqueurs"]), id="set-key", placeholder="f8, ctrl+e…")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-refresh"], classes="label", id="lbl-refresh")
                            yield Input(str(self.options["actualisation_minutes"]), id="set-refresh", type="integer")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-spoiler"], classes="label", id="lbl-spoiler")
                            yield Switch(value=bool(self.options.get("anti_spoiler")), id="set-spoiler")
                        with Horizontal(classes="row"):
                            yield Static(t["lbl-ascii"], classes="label", id="lbl-ascii")
                            yield Switch(value=bool(self.options.get("ascii")), id="set-ascii")
                        yield Static(Text(t["modules-title"], style="bold"), id="modules-title")
                        yield OptionList(id="set-modules")
                        with Horizontal(classes="row"):
                            yield Button(t["save-settings"], id="save-settings", variant="primary")
                        yield Static("", id="settings-note")
        yield Prompt(completions())
        yield Footer()

    def tx(self, value):
        """ASCII twin of a text when the terminal cannot show the glyphs (Réglages → mode ASCII)."""
        if not self.options.get("ascii"):
            return value
        if isinstance(value, Text):
            copy = value.copy()
            copy.plain = value.plain.translate(ASCII)
            return copy
        return str(value).translate(ASCII)

    def language_value(self) -> str:
        """The language shown in the Réglages picker: the saved choice, else the one in use."""
        return i18n.normalize(str(self.options.get("langue") or "")) or i18n.current()

    def language_note(self) -> Text:
        """FFXIV_GUIDE_LANG, when set, overrides the picker: say so next to it."""
        forced = i18n.normalize(os.environ.get("FFXIV_GUIDE_LANG"))
        if not forced:
            return Text("")
        return Text(_("Imposée par FFXIV_GUIDE_LANG : {language}", language=i18n.NAMES[forced]), style="#f6c96b")

    def marker_label(self, width: int) -> str:
        return "✕" if width < 60 else "✕ " + _("Marqueurs") if width < 100 else "✕ " + _("Effacer marqueurs")

    def marker_tip(self) -> str:
        return _("Efface les marqueurs posés par le guide sur la carte du jeu · {key}", key=(self.marker_binding or "f8").upper())

    def tab_tip(self, key: str, index: int) -> str:
        return f"{VIEW_BY_KEY[key].command.help}" + (f" · Alt+{index + 1}" if index < 9 else "")

    def tab_index(self, key: str) -> int:
        for space in SPACES:
            if key in space.tabs:
                return space.tabs.index(key)
        return 0

    def binding_texts(self) -> dict[str, str]:
        return {"search": _("Rechercher"), "back": _("Retour"), "forward": _("Avancer"), "escape": _("Fermer"),
                "refresh": _("Actualiser"), "drawer": _("Fiche"), "favorite": _("Favori"), "copy_page": _("Copier la page"),
                "filter": _("Filtrer"), "sort": _("Trier"), "rail": _("Menu"), "prompt": _("Saisie"), "help": _("Aide"),
                "history": _("Historique"), "clear_history": _("Effacer l’historique"), "quit": _("Quitter"),
                "clear_markers": _("Effacer marqueurs")}

    def retranslate_bindings(self) -> None:
        """Footer descriptions in the current language (the class BINDINGS are written in French)."""
        names = self.binding_texts()
        try:
            table = self._bindings.key_to_bindings
            for key, found in list(table.items()):
                table[key] = [replace(binding, description=names[binding.action]) if binding.description and binding.action in names
                              else binding for binding in found]
            self.screen.refresh_bindings()
        except Exception:  # noqa: BLE001 - private Textual structure: worst case the footer stays as it was
            pass

    def apply_texts(self) -> None:
        """Puts every fixed text of the window in the current language (at start and when the language changes)."""
        t = self.texts()
        for name, key in (("search", "tip-search"), ("markers-info", "tip-markers-info"), ("refresh", "tip-refresh"),
                          ("back", "tip-back"), ("forward", "tip-forward"), ("pin", "tip-pin"), ("copy-page", "tip-copy-page"),
                          ("raw", "tip-raw")):
            self.find(name, Button).tooltip = t[key]
        self.find("copy-page", Button).label = t["copy-page"]
        self.find("favorites-title").update(Text(t["favorites-title"], style="bold"))
        self.find("filter", Input).placeholder = t["filter"]
        try:
            self.find("section", Select).prompt = t["section"]
        except Exception:  # noqa: BLE001
            pass
        self.find("prompt", Prompt).translate()
        for key in ("claude", "theme", "density", "language", "key", "refresh", "spoiler", "ascii"):
            self.find(f"lbl-{key}").update(t[f"lbl-{key}"])
        self.find("modules-title").update(Text(t["modules-title"], style="bold"))
        self.find("save-settings", Button).label = t["save-settings"]
        for name, choices in (("set-theme", theme_choices()), ("set-density", density_choices())):
            picker = self.find(name, Select)
            chosen = picker.value
            with picker.prevent(Select.Changed):
                picker.set_options(choices)
                picker.value = chosen
        self.find("set-language-note").update(self.language_note())
        for tab in self.main_screen.query(".tab"):
            tab.label = tab_label(tab.name)
            tab.tooltip = self.tab_tip(tab.name, self.tab_index(tab.name))
        self.paint_modules()
        self.retranslate_bindings()
        self.size_class = ""
        if self.is_mounted and self.size.width:
            self.apply_size(self.size.width, self.size.height)
        self.find("clear-markers", Button).tooltip = self.marker_tip()
        self.show_markers_info()

    def home_order(self) -> list[str]:
        """Visible home modules, in order. Modules added after the order was saved appear at the end
        instead of staying hidden (those the player had hidden stay hidden)."""
        order = [key for key in (self.options.get("accueil") or DEFAULT_ORDER) if key in DASHBOARD_KEYS]
        if self.options.get("accueil"):
            known = self.options.get("accueil_connus") or self.options["accueil"]
            order += [key for key in DEFAULT_ORDER if key not in order and key not in known]
        return order

    def arrange_dashboard(self):
        """Order and visibility of the home modules (Réglages → Accueil)."""
        order = self.home_order()
        grid = self.find("cards", Grid)
        previous = None
        for key in DASHBOARD_KEYS:
            self.main_screen.query_one(f"#card-{key}", Card).display = key in order
        for key in order:
            card = self.main_screen.query_one(f"#card-{key}", Card)
            if previous is None:
                grid.move_child(card, before=0)
            else:
                grid.move_child(card, after=previous)
            previous = card

    def find(self, name, cls=Static):
        """Widgets of the main screen, even while a dialog or the search palette is on top."""
        return self.main_screen.query_one(f"#{name}", cls)

    @property
    def main_screen(self):
        return self.screen_stack[0] if self.screen_stack else self.screen

    @property
    def alive(self) -> bool:
        """False while the app shuts down: timers and background tasks then stop painting."""
        return (self.is_running and not self.closing and bool(self.screen_stack)
                and self.main_screen.is_attached and bool(self.main_screen.query("#status")))

    def on_unmount(self):
        self.closing = True
        for timer in self.timers:
            timer.stop()

    def on_mount(self):
        self.apply_options()
        self.apply_texts()
        self.apply_size(self.size.width, self.size.height)
        self.update_connection()
        self.render_page()
        self.find("prompt", Prompt).focus()
        self.timers = [self.set_interval(3, self.update_connection), self.set_interval(1, self.tick),
                       self.set_interval(15 * 60, self.refresh_news)]
        self.refresh_news()

    def on_resize(self, event):
        if self.is_mounted:
            self.apply_size(event.size.width, event.size.height)

    def apply_size(self, width, height):
        search_button = self.find("search", Button)
        search_button.label = "⌕" if width < 90 else "⌕ " + _("Rechercher")
        if not self.clearing_markers:
            self.find("clear-markers", Button).label = self.marker_label(width)
        self.screen.set_class(width >= 130, "wide-fiche")
        self.find("brand").update("◆" if width < 60 else "◆ ff14")
        self.screen.set_class(width < 110, "narrow")
        self.screen.set_class(width < 76, "tiny")
        self.screen.set_class(height < 26, "short")
        rail = self.find("rail", OptionList)
        size_class = "tiny" if width < 76 else "narrow" if width < 110 else "wide"
        if size_class != self.size_class:
            # The rail shows glyphs only when space is tight (options are replaced in place: no remount).
            highlighted = rail.highlighted
            rail.clear_options()
            rail.add_options([Option(self.tx(space.glyph if size_class == "narrow" else f"{space.glyph}  {space.label}"), id=space.key)
                              for space in SPACES])
            rail.highlighted = highlighted
            self.size_class = size_class
        if self.page.kind == "result" and self.find("content", ContentSwitcher).current == "tablepane":
            self.paint_table()

    def apply_options(self):
        self.arrange_dashboard()
        self.size_class = ""                     # rebuild the rail labels (ASCII mode may have changed)
        if self.is_mounted and self.size.width:
            self.apply_size(self.size.width, self.size.height)
        try:
            from . import views as view_module
        except ImportError:
            import views as view_module
        view_module.ANTI_SPOILER = bool(self.options.get("anti_spoiler"))
        self.presentation_cache = None
        theme = self.options.get("theme", "violet")
        for key in THEMES:
            self.screen.set_class(theme == key and key != "violet", f"theme-{key}")
        self.screen.set_class(self.options.get("densite") == "confort", "confort")
        key = str(self.options.get("raccourci_marqueurs") or "f8").strip().lower()
        if key != self.marker_binding:
            try:
                self.bind(key, "clear_markers", description=_("Effacer marqueurs"), show=True)
                self.marker_binding = key
            except Exception:  # noqa: BLE001 - an invalid key name must not break the app
                self.bind("f8", "clear_markers", description=_("Effacer marqueurs"), show=True)
                self.marker_binding = "f8"
        self.find("clear-markers", Button).tooltip = self.marker_tip()

    # ----------------------------------------------------------------- connection and status

    def update_connection(self):
        if not self.alive:
            return
        try:
            bridge = paths.find_bridge()
            ready = (bridge / "ready").stat()
            link = (str(bridge), ready.st_mtime_ns)
        except (OSError, ValueError, TypeError):
            bridge, link = None, None
        if link != self.link:
            self.link = link
            if link:
                self.identity = diagnostic.identity(bridge) or {}
                self.stale_dll = bool(diagnostic.stale_warning(bridge))
                self.profile = None
                self.profile_checked = float("-inf")
                self.home.clear()
            self.show_banner()
            if self.page.kind == "dashboard":
                self.refresh_dashboard()
        if self.link and not self.profile_loading and time.monotonic() - self.profile_checked >= 45:
            self.profile_loading = True
            self.refresh_profile(self.link)
        self.show_status()

    @work(group="profile")
    async def refresh_profile(self, link):
        try:
            reply = await tui.ask_guide(["perso"], private_profile=True)
            if link != self.link:
                return
            self.profile_checked = time.monotonic()
            info = reply.data if reply.ok and isinstance(reply.data, dict) else {}
            character = str(info.get("personnage") or "") or None
            if self.character and character and character != self.character:
                # Another character logged in: nothing cached for the previous one may be shown.
                self.session_cache.clear()
                self.home.clear()
                # Les pages de l'ancien personnage ne doivent pas revenir avec Alt+← / Alt+→.
                self.back_stack.clear()
                self.forward_stack.clear()
                self.notify(_("Personnage changé : {character}.", character=character))
            self.character = character
            self.profile = reply
            if not self.alive:
                return
            self.show_status()
            self.show_banner()
            if self.page.kind == "dashboard" and reply.ok:
                self.refresh_dashboard()
        finally:
            self.profile_loading = False

    def show_status(self):
        line = Text()
        if not self.link:
            line.append("● " + _("Hors ligne"), style="#ff8f8f")
            line.append(" · " + _("lance FFXIV et active Guide FFXIV Terminal"), style="#8d86a3")
        elif self.profile is None:
            line.append("● " + _("Connexion…"), style="#f6c96b")
        elif not self.profile.ok:
            line.append("● " + _("Personnage indisponible"), style="#f6c96b")
        else:
            line.append("● " + _("Connecté"), style="#8fe3a9")
            info = self.profile.data if isinstance(self.profile.data, dict) else {}
            for value, style in ((info.get("personnage"), "bold"), (f"{info.get('job') or ''} {info.get('niveau') or ''}".strip(), ""),
                                 (info.get("zone"), "#c7a6ff")):
                if value:
                    line.append("  ·  ", style="#5e5874")
                    line.append(str(value), style=style)
        world = self.news_reply.data.get("monde") if self.news_reply and isinstance(self.news_reply.data, dict) else None
        if isinstance(world, dict):
            good = world.get("status") == "En ligne"
            line.append("  ·  ", style="#5e5874")
            line.append(f"{world.get('name')} {'●' if good else '▲'} {world.get('status')}", style="#8fe3a9" if good else "#ff8f8f")
        self.find("status").update(line)

    def show_banner(self, text: str = "", info: bool = False):
        banner = self.find("banner")
        if not text and self.link and self.stale_dll:
            text = _("Une nouvelle version du plugin est installée mais le jeu utilise encore l’ancienne : /xlplugins → désactive puis réactive Guide FFXIV Terminal.")
        if not text and self.news_reply and isinstance(self.news_reply.data, dict):
            now = datetime.now(timezone.utc)
            for item in self.news_reply.data.get("maintenances") or []:
                start, end = parse_time(item.get("debut")), parse_time(item.get("fin"))
                if start and start - now < timedelta(hours=3) and (not end or end > now):
                    state = _("en cours") if start <= now else until(start)
                    text = _("Maintenance {state} : {title} · {when} (Lodestone officiel)", state=state, title=item.get("titre"),
                             when=item.get("quand"))
                    info = start > now
                    break
        banner.update(Text(text))
        banner.set_class(bool(text), "-on")
        banner.set_class(info, "-info")

    def tick(self):
        """Every second: live countdowns only (no request)."""
        if not self.alive:
            return
        if self.page.kind == "dashboard":
            self.paint_card("echeances")
        if self.page.kind == "dashboard" and self.link and self.profile and self.profile.ok and not self.home_loading:
            minutes = max(1, int(self.options.get("actualisation_minutes") or 3))
            stamps = [stamp for __, stamp in self.home.values()]
            if not stamps or time.time() - min(stamps) > minutes * 60:
                self.refresh_dashboard()

    def refresh_news(self, force: bool = False):
        if not self.news_loading:
            self.news_loading = True
            self.load_news(force)

    @work(group="news")
    async def load_news(self, force: bool):
        """Official news, downloaded in a thread (never blocks the interface); the cached copy shows at once."""
        try:
            reply = await tui.ask_guide(["actualites", *(["--forcer"] if force else [])])
            if reply.data is not None:
                self.news_reply = reply
        finally:
            self.news_loading = False
        if self.alive:
            self.show_status()
            self.show_banner()
            if self.page.kind == "dashboard":
                self.paint_card("evenements-ffxiv")
                self.paint_card("agenda")

    # ----------------------------------------------------------------- navigation

    def go(self, page: Page, *, push: bool = True):
        """Shows a page; the current one goes to the back stack with its state (filter, sort, row, scroll)."""
        self.save_state()
        if push and page is not self.page:
            self.back_stack.append(self.page)
            del self.back_stack[:-50]
            self.forward_stack.clear()
        self.page = page
        # Only pages that belong to a space are its "last page" (a fiche opened from the home stays out of it).
        own = "accueil" if page.kind == "dashboard" else (space_of(page.argv).key if page.argv and space_of(page.argv) else "")
        if own:
            self.space_last[own] = page
        self.render_page()

    def space_for(self, page: Page) -> str:
        if page.kind == "dashboard":
            return "accueil"
        if page.kind == "settings" or page.library == "help":
            return "reglages"
        if page.library in {"history", "favorites"}:
            return "suivi"
        found = space_of(page.argv) if page.argv else None
        return found.key if found else page.space

    def save_state(self):
        page = self.page
        if page.kind == "result":
            table = self.find("rows", ResultTable)
            page.cursor = table.cursor_row
            page.scroll = table.scroll_y
        elif page.kind == "dashboard":
            page.scroll = self.find("dashboard", VerticalScroll).scroll_y

    def action_back(self):
        """Previous page, as it was left (open drawer included). Escape closes the drawer instead."""
        if self.back_stack:
            self.save_state()
            self.forward_stack.append(self.page)
            self.page = self.back_stack.pop()
            self.render_page()

    def action_forward(self):
        if self.forward_stack:
            self.save_state()
            self.back_stack.append(self.page)
            self.page = self.forward_stack.pop()
            self.render_page()

    def action_escape(self):
        if self.focused is self.find("filter", Input) and self.page.filter_text:
            self.find("filter", Input).value = ""
        elif self.page.detail is not None:
            self.page.cursor = self.find("rows", ResultTable).cursor_row
            self.page.detail = None
            self.render_page()
            self.find("rows", ResultTable).focus()
        elif self.focused is self.find("prompt", Prompt):
            self.find("rail", OptionList).focus()
        else:
            self.action_back()

    @on(OptionList.OptionSelected, "#rail")
    def rail_selected(self, event):
        self.open_space(event.option.id)
        if self.find("rail", OptionList).has_class("-forced"):
            self.action_rail()

    def resume(self):
        """Back to the last fiche or progress view, exactly as it was left (filter, sort, row, scroll)."""
        page = self.resumable()
        if page is None:
            self.notify(_("Rien à reprendre pour l’instant : ouvre une quête, un objet ou une collection."))
            return
        self.go(page)

    def resumable(self) -> Page | None:
        return next((page for page in reversed(self.history) if page.argv and page.argv[0] in RESUMABLE and page.replies), None)

    def open_space(self, key: str):
        """Coming back to a space reopens the page left there, exactly as it was."""
        if key == "accueil":
            self.go(self.space_last.get("accueil") or Page("dashboard", _("Tableau de bord")))
        elif key == "reglages" and "reglages" not in self.space_last:
            self.open_settings()
        elif key in self.space_last:
            self.go(self.space_last[key])
        else:
            space = SPACE_BY_KEY[key]
            self.open_command(VIEW_BY_KEY[space.tabs[0]].argv)

    def action_tab(self, index: int):
        space = SPACE_BY_KEY.get(self.space_for(self.page))
        if space and index < len(space.tabs):
            self.open_view_key(space.tabs[index])

    def open_view_key(self, key: str):
        view = VIEW_BY_KEY[key]
        if view.form or (view.command.required and len(view.argv) == 1):
            self.push_screen(CommandForm(view), lambda args: self.open_command(args) if args else None)
        else:
            self.open_command(view.argv)

    def action_rail(self):
        rail = self.find("rail", OptionList)
        if self.screen.has_class("tiny"):
            rail.toggle_class("-forced")
        if rail.display:
            rail.focus()

    def action_prompt(self):
        self.find("prompt", Prompt).focus()

    def action_search(self):
        self.action_command_palette()

    def action_help(self):
        self.go(Page("library", _("Aide et raccourcis"), library="help"))

    def action_history(self):
        self.go(Page("library", _("Historique de navigation"), library="history"))

    def open_settings(self):
        self.go(Page("settings", _("Réglages du terminal")))

    def action_clear_history(self):
        self.history.clear()
        prompt = self.find("prompt", Prompt)
        prompt.history.clear()
        prompt.position = 0
        if self.page.library == "history":
            self.render_page()
        self.notify(_("Historique effacé."))

    # ----------------------------------------------------------------- requests

    def open_command(self, argv, *, confirmed: bool = False):
        """Opens a guide command as a page (asks first only for destructive actions)."""
        argv = tuple(argv)
        if not argv:
            return
        if argv[0] == "carte" and argv[1:2] == ("efface",):
            self.action_clear_markers()
            return
        warning = needs_confirmation(argv)
        if warning and not confirmed:
            self.push_screen(ConfirmCommand(argv, command_text(argv), warning),
                             lambda accepted: self.open_command(argv, confirmed=True) if accepted else None)
            return
        view = view_for(argv)
        title = (tab_label(view.key) if view and view.key == " ".join(argv) else view.label if view else command_text(argv))
        if len(argv) > len(view.argv if view else ()) and argv[0] in {"quete", "objet", "prix", "liquidite", "vendeur", "inventaire", "butin", "objectif", "suite"}:
            title = f"{view.label} · {' '.join(argv[len(view.argv):])}" if view else title
        page = Page("result", title, argv, loading=True, space=self.space_for(self.page) or "accueil")
        self.go(page)
        self.load(page)

    def open_text(self, text: str):
        page = Page("result", text[:60], text=text, loading=True, space=self.space_for(self.page) or "accueil",
                    context=list(self.page.replies) if self.page.kind == "result" and not self.page.claude else [])
        self.go(page)
        self.load(page)

    def load(self, page: Page):
        page.loading = True
        if page.argv and not self.link and page.argv in self.session_cache:
            reply, stamp = self.session_cache[page.argv]
            page.replies, page.stamp, page.cached, page.loading = [reply], stamp, True, False
            self.remember(page)
            self.render_page()
            return
        self.run_request(page, self.link, self.use_claude)

    @work(group="requests")
    async def run_request(self, page: Page, link, use_claude: bool):
        async with self.request_lock:
            try:
                if page.argv:
                    replies = [await tui.ask_guide(list(page.argv))]
                else:
                    plan, replies, page.claude = await tui.answer(page.text, use_claude, page.context)
                    prompt = replies[0].extra.get("prompt") if page.claude and replies else None
                    page.title = _("Prompt ChatGPT") if prompt else "Claude" if page.claude else plan.label
                    if prompt and self.alive:
                        self.copy_to_clipboard(prompt)
                        self.notify(_("Prompt copié : colle-le dans ChatGPT. Rien n’a été envoyé."), timeout=5)
                    if not page.claude and len(replies) == 1 and replies[0].argv:
                        page.argv = tuple(replies[0].argv)
                page.replies = list(replies)
                page.stamp = time.time()
                data = replies[0].data if replies and isinstance(replies[0].data, dict) else {}
                if page.argv[:1] in (("quete",), ("objet",)) and data.get("nom"):
                    hidden = self.options.get("anti_spoiler") and data.get("principaleNonTerminee")
                    page.title = _("Quête de l’épopée (masquée)") if hidden else str(data["nom"])
                page.cached = False
                page.link = link
                first = page.replies[0] if page.replies else None
                if first and first.ok and page.argv[:1] in (("carte",), ("chasse",)) and page.argv[1:2] != ("efface",):
                    data = first.data if isinstance(first.data, dict) else {}
                    data = data.get("carte") if isinstance(data.get("carte"), dict) else data
                    count = data.get("places") if isinstance(data.get("places"), int) else None
                    if count is None:
                        count = marker_count(first.lines[0] if first.lines else "")
                    if count:
                        self.last_markers = {"count": count, "title": str(data.get("titre") or page.title), "page": page, "stamp": time.time()}
                for reply in page.replies:
                    if reply.ok and reply.argv and link and COMMANDS.get(reply.argv[0]) and COMMANDS[reply.argv[0]].kind != "local" \
                            and not is_effect(reply.argv):   # une action n'est jamais « rejouée » depuis le cache
                        self.session_cache[tuple(reply.argv)] = (reply, page.stamp)
                        self.session_cache.move_to_end(tuple(reply.argv))
                        while len(self.session_cache) > MAX_CACHE:
                            self.session_cache.popitem(last=False)
                if page.argv and page.replies and not page.replies[0].ok and not self.link and page.argv in self.session_cache:
                    reply, page.stamp = self.session_cache[page.argv]
                    page.replies, page.cached = [reply], True
            except OSError as error:
                page.replies = [tui.Reply(False, [str(error)], 0)]
            finally:
                page.loading = False
        self.remember(page)
        if self.alive:
            self.show_markers_info()
        if page is self.page and self.alive:
            self.render_page()
        if page.argv[:1] == ("farmgils",) and page is self.page and self.alive and page.replies \
                and getattr(page.replies[0], "extra", {}).get("suivi"):
            self.set_timer(30, lambda: self.page is page and not page.loading and self.load(page))
        if page.argv == ("nettoyage",) and page is self.page and self.alive:
            # After each manual sale the list must follow: re-read while the page stays open.
            self.set_timer(15, lambda: self.page is page and not page.loading and self.load(page))
        if page.argv[:1] == ("farmdonjon",) and page is self.page and self.alive and page.replies \
                and isinstance(page.replies[0].data, dict) and page.replies[0].data.get("actif"):
            # Farm en cours : les objets obtenus se relisent tout seuls pendant que la page reste ouverte. La relecture lit
            # seulement l'ÉTAT (`farmdonjon etat`) : relancer la commande d'origine (`farmdonjon doma`) redémarrait le farm et
            # rouvrait la fenêtre de mission du jeu toutes les 10 s (bug du 30/11).
            page.argv = reload_argv(page.argv)
            self.set_timer(10, lambda: self.page is page and not page.loading and self.load(page))
        if page.argv[:1] == ("cache",) and page.replies and isinstance(page.replies[0].data, dict):
            job = page.replies[0].data.get("job") or {}
            if job.get("enCours") and page is self.page:
                page.argv = reload_argv(page.argv)   # suivre l'avancement sans relancer « reconstruire »
                self.set_timer(1.5, lambda: self.page is page and self.load(page))

    def remember(self, page: Page):
        if page not in self.history:
            self.history.append(page)
            del self.history[:-MAX_HISTORY]

    def action_refresh(self):
        page = self.page
        if page.kind == "dashboard":
            self.profile_checked = float("-inf")
            self.update_connection()
            self.refresh_dashboard(force=True)
        elif page.kind == "result" and not page.loading:
            page.argv = reload_argv(page.argv)   # F5 relit l'état, ne rejoue jamais une commande à effet
            self.load(page)
            self.render_page()
        else:
            self.render_page()

    # ----------------------------------------------------------------- markers (always available)

    def action_clear_markers(self):
        if self.clearing_markers:
            return
        self.clearing_markers = True
        button = self.find("clear-markers", Button)
        button.label = "✕ " + _("Effacement…")
        button.add_class("-busy")
        self.clear_markers()

    @work(group="markers")
    async def clear_markers(self):
        """Runs `carte efface` and reports only what the plugin confirmed."""
        try:
            if not self.link:
                self.notify(_("Plugin déconnecté : les marqueurs n’ont pas été effacés."), severity="error", timeout=6)
                return
            reply = await tui.ask_guide(["carte", "efface"])
            if reply.ok:
                self.last_markers = None
                self.notify(_("Marqueurs du guide effacés (confirmé par le plugin). Tes autres marqueurs ne sont pas touchés."),
                            title=_("Carte du jeu"), timeout=4)
            else:
                self.notify(_("Échec : {reason}", reason=reply.lines[0] if reply.lines else _("pas de réponse du plugin.")),
                            severity="error", title=_("Marqueurs non effacés"), timeout=8)
        finally:
            self.clearing_markers = False
            if self.alive:
                self.reset_marker_button()

    def reset_marker_button(self):
        button = self.find("clear-markers", Button)
        button.label = self.marker_label(self.size.width)
        button.remove_class("-busy")
        self.show_markers_info()

    def show_markers_info(self):
        """Only what the guide itself placed and the plugin confirmed during this session."""
        info = self.find("markers-info", Button)
        marked = self.last_markers
        info.set_class(marked is not None, "-on")
        if marked:
            info.label = f"⌖ {marked['count']}"
            info.tooltip = _("{count} point(s) posé(s) par le guide ({title}) — confirmé par le plugin. Clic : revoir la liste, rouvrir la carte.",
                             count=marked["count"], title=marked["title"])

    # ----------------------------------------------------------------- rendering

    def render_page(self):
        page = self.page
        space_key = self.space_for(page)
        rail = self.find("rail", OptionList)
        index = next((i for i, space in enumerate(SPACES) if space.key == space_key), None)
        if index is not None and rail.highlighted != index:
            rail.highlighted = index
        for space in SPACES:
            self.find(f"tabs-{space.key}", Horizontal).display = space.key == (space_key or "accueil")
        current_key = " ".join(page.argv)
        for tab in self.main_screen.query(".tab"):
            tab.set_class(tab.name == current_key, "-active")
            if tab.name == current_key and tab.parent and tab.parent.display:
                self.call_after_refresh(lambda tab=tab: tab.scroll_visible(animate=False))
        self.find("tabbar", HorizontalScroll).display = space_key not in ("", "accueil")
        self.find("back", Button).disabled = not self.back_stack
        self.find("forward", Button).disabled = not self.forward_stack
        self.find("title").update(Text(self.page_title(page)))
        self.find("meta").update(self.meta_text(page))
        pin = self.find("pin", Button)
        pin.display = bool(page.argv and page.argv[0] in COMMANDS)
        pin.label = "★" if page.argv in self.favorites else "☆"
        self.find("copy-page", Button).display = page.kind == "dashboard" or (page.kind == "result" and bool(page.replies) and not page.loading)
        raw = self.find("raw", Button)
        raw.display = page.kind == "result" and bool(page.replies) and not page.claude
        raw.label = _("Vue") if page.raw else _("Texte")

        switcher = self.find("content", ContentSwitcher)
        if page.kind != "result" or (page.loading and not page.replies):
            self.find("page-buttons", Horizontal).display = False
        if page.kind == "dashboard":
            switcher.current = "dashboard"
            self.paint_dashboard()
            self.find("dashboard", VerticalScroll).scroll_to(y=page.scroll, animate=False)
        elif page.kind == "library":
            switcher.current = "library"
            self.paint_library()
        elif page.kind == "settings":
            switcher.current = "settings"
            self.find("set-claude", Switch).value = self.use_claude
            self.find("set-language-note").update(self.language_note())
            self.paint_modules()
        elif page.loading and not page.replies:
            switcher.current = "loadingpane"
            what = command_text(page.argv) if page.argv else page.text
            self.find("loading-text").update(Text(_("Claude consulte le guide… {what}", what=what) if not page.argv
                                                  else _("Lecture du jeu… {what}", what=what)))
        else:
            self.pres = self.presentation_for(page)
            self.paint_buttons()
            if self.pres.kind == "table":
                switcher.current = "tablepane"
                self.paint_table()
            else:
                switcher.current = "fichepane"
                self.paint_fiche()
        self.call_after_refresh(self.settle_focus)

    def page_title(self, page: Page) -> str:
        """Fixed pages are titled in the current language even when opened before a language change."""
        if page.kind == "dashboard":
            return _("Tableau de bord")
        if page.kind == "settings":
            return _("Réglages du terminal")
        if page.kind == "library" and page.library == "help":
            return _("Aide et raccourcis")
        if page.kind == "library" and page.library == "history":
            return _("Historique de navigation")
        return page.title

    def settle_focus(self):
        """After a page change, keep the focus somewhere visible and useful (never on a hidden list)."""
        if not self.alive or self.screen is not self.main_screen:
            return
        focused = self.focused
        keep = {"prompt", "rail", "filter"}
        if focused is not None and focused.id in keep:
            return
        if focused is not None and focused.is_on_screen and focused.display and focused.id not in {"drawer-actions", "fiche-links"}:
            return
        current = self.find("content", ContentSwitcher).current
        target = {"tablepane": "rows", "fichepane": "fiche-links", "library": "library", "dashboard": "favorites"}.get(current)
        if target:
            widget = self.find(target, OptionList if target in {"fiche-links", "library", "favorites"} else ResultTable)
            if widget.display and (not isinstance(widget, OptionList) or widget.option_count):
                widget.focus()
                return
        self.find("prompt", Prompt).focus()

    def presentation_for(self, page: Page) -> Presentation:
        """Built once per answer (sorting, filtering and selection reuse it)."""
        key = (id(page), id(page.replies), len(page.replies), page.raw, page.claude)
        if self.presentation_cache is None or self.presentation_cache[0] != key:
            self.presentation_cache = (key, present(page.argv, page.replies, page.claude, page.raw))
        return self.presentation_cache[1]

    def meta_text(self, page: Page) -> Text:
        meta = Text()
        if page.kind != "result":
            return meta
        if page.loading:
            meta.append(_("chargement…"), style="#f6c96b")
            return meta
        errors = sum(not reply.ok for reply in page.replies)
        source = "Claude" if page.claude else _("Guide")
        if errors and errors == len(page.replies):
            meta.append(_("erreur"), style="#ff8f8f")
        else:
            meta.append(source + " ", style="#8fe3a9" if not page.cached else "#f6c96b")
        if page.cached:
            meta.append(_("· copie de session, jeu hors ligne · il y a {age}", age=self.age(page.stamp)) + "   ", style="#f6c96b")
        elif page.stamp:
            meta.append(_("· il y a {age}", age=self.age(page.stamp)) + "   ", style="#8d86a3")
        if page.argv:
            meta.append(command_text(page.argv), style="#5e5874")
        return meta

    @staticmethod
    def age(stamp: float) -> str:
        seconds = max(0, int(time.time() - stamp))
        return (_("{n} s", n=seconds) if seconds < 60 else _("{n} min", n=seconds // 60) if seconds < 3600
                else _("{n} h", n=seconds // 3600))

    def paint_buttons(self):
        """Page switches (e.g. Nettoyage : couleurs en jeu ON/OFF): persistent buttons, relabelled per page."""
        buttons = list(getattr(self.pres, "buttons", []) or [])
        self.find("page-buttons", Horizontal).display = bool(buttons)
        self.page_buttons = {}
        for index in range(3):
            button = self.find(f"pbtn-{index}", Button)
            if index < len(buttons):
                label, argv, kind = buttons[index]
                button.label = self.tx(label)
                button.variant = "success" if label.endswith("ON") else "default"
                button.display = True
                self.page_buttons[f"pbtn-{index}"] = (argv, kind)
            else:
                button.display = False

    def paint_table(self):
        page = self.page
        pres = self.pres
        tables = {table.key: table for table in pres.tables}
        if page.section not in tables:
            page.section = pres.default if pres.default in tables else (pres.tables[0].key if pres.tables else "")
        model = tables.get(page.section)
        columns = list(model.columns) if model else []
        rows = list(model.rows) if model else []
        shown = self.visible_columns(model, page) if model else []
        picker = self.find("section", Select)
        picker.display = len(pres.tables) > 1
        if len(pres.tables) > 1:
            with picker.prevent(Select.Changed):
                picker.set_options([(Text(table.title), table.key) for table in pres.tables])
                picker.value = page.section
        filter_box = self.find("filter", Input)
        if filter_box.value != page.filter_text:
            with filter_box.prevent(Input.Changed):
                filter_box.value = page.filter_text
        words = normalize(page.filter_text).split()
        if words:
            rows = [item for item in rows if all(word in normalize(" ".join(
                cell.plain if isinstance(cell, Text) else str(cell) for cell in item.cells) + " " + " ".join(item.details)) for word in words)]
        if page.sort_column is not None and page.sort_column < len(columns):
            column = page.sort_column
            rows.sort(key=lambda item: item.sort[column] if column < len(item.sort) else (3, ""), reverse=page.reverse)
        self.rows = rows
        summary = pres.summary if pres.summary.plain else Text(page.replies[0].lines[0] if page.replies and page.replies[0].lines else "")
        self.find("summary").update(self.tx(summary))
        table = self.find("rows", ResultTable)
        table.clear(columns=True)
        available = self.find("desk", Vertical).size.width or self.size.width
        if page.detail is not None and not self.screen.has_class("tiny"):
            available -= (34 if self.screen.has_class("narrow") else 44) + 1
        available = max(30, available - 2 * len(columns) - 2)
        widths = []
        for index in shown:
            values = [item.cells[index] for item in rows[:400] if index < len(item.cells)]
            widths.append(min(60, max([Text(columns[index]).cell_len + 2] + [
                value.cell_len if isinstance(value, Text) else Text(str(value)).cell_len for value in values])))
        while sum(widths) > available and max(widths) > 8:
            widths[widths.index(max(widths))] -= 1
        for position, index in enumerate(shown):
            label = Text(columns[index])
            if page.sort_column == index:
                label.append(" ↓" if page.reverse else " ↑", style="#ff8fc8")
            table.add_column(label, width=widths[position])
        for item in rows:
            table.add_row(*[self.tx(item.cells[index] if isinstance(item.cells[index], Text)
                                    else Text(str(item.cells[index]), overflow="ellipsis", no_wrap=True)) for index in shown])
        if not rows and shown:
            table.add_row(*([Text(_("Aucune ligne") if not words else _("Aucune correspondance pour ce filtre"), style="#8d86a3")]
                            + [Text("")] * (len(shown) - 1)))
        elif rows and page.cursor:
            table.move_cursor(row=min(page.cursor, len(rows) - 1), animate=False)
        if page.scroll:
            self.call_after_refresh(lambda: table.scroll_to(y=page.scroll, animate=False))
        self.paint_drawer()

    def visible_columns(self, model, page) -> list[int]:
        """Columns that fit: the table's dispensable ones go first, never the first two."""
        shown = list(range(len(model.columns)))
        available = (self.find("desk", Vertical).size.width or self.size.width) - 4
        if page.detail is not None and not self.screen.has_class("tiny"):
            available -= 35 if self.screen.has_class("narrow") else 45
        def needed(indexes):
            return sum(max(6, min(18, Text(model.columns[index]).cell_len + 2)) + 2 for index in indexes) + 14
        for index in model.drop:
            if needed(shown) <= available:
                break
            if index in shown and index > 1:
                shown.remove(index)
        return shown

    def paint_drawer(self):
        page = self.page
        drawer = self.find("drawer", Vertical)
        row = self.rows[page.detail] if page.detail is not None and page.detail < len(self.rows) else None
        drawer.set_class(row is not None, "-on")
        actions = self.find("drawer-actions", OptionList)
        actions.clear_options()
        self.drawer_actions = {}
        if row is None:
            return
        self.find("drawer-title").update(Text(row.title))
        self.find("drawer-body").update(self.tx(tui.render(row.details or [_("Aucun détail supplémentaire.")])))
        options = []
        for index, (label, argv, kind) in enumerate(row.actions):
            key = f"a{index}"
            self.drawer_actions[key] = (argv, kind)
            options.append(Option(self.tx(Text(("⌖ " if kind == "map" else "⧉ " if kind == "copy" else "✎ " if kind == "note" else "› ") + label)), id=key))
        actions.add_options(options)

    @on(DataTable.RowSelected, "#rows")
    def row_selected(self, event):
        """Enter (or click) opens the row's drawer; Enter again on the same row runs its main action."""
        row = event.cursor_row
        if not 0 <= row < len(self.rows):
            return
        page = self.page
        if page.detail == row and self.rows[row].actions:
            argv, kind = self.rows[row].actions[0][1], self.rows[row].actions[0][2]
            self.perform(argv, kind)
            return
        was_open = page.detail is not None
        page.detail = page.cursor = row
        if was_open:
            self.paint_drawer()          # same width: no need to rebuild the table
        else:
            self.paint_table()           # the table narrows to make room for the drawer

    @on(DataTable.RowHighlighted, "#rows")
    def row_highlighted(self, event):
        # When the drawer is open, it follows the cursor (fast browsing without extra keys).
        if self.page.detail is not None and 0 <= event.cursor_row < len(self.rows) and event.cursor_row != self.page.detail:
            self.page.detail = event.cursor_row
            self.page.cursor = event.cursor_row
            self.paint_drawer()

    @on(DataTable.HeaderSelected, "#rows")
    def header_selected(self, event):
        model = next((table for table in self.pres.tables if table.key == self.page.section), None)
        shown = self.visible_columns(model, self.page) if model else []
        self.set_sort(shown[event.column_index] if event.column_index < len(shown) else event.column_index)

    def set_sort(self, column: int):
        page = self.page
        page.reverse = not page.reverse if page.sort_column == column else False
        page.sort_column = column
        page.detail = None
        self.paint_table()

    def action_sort(self):
        if self.find("content", ContentSwitcher).current == "tablepane":
            model = next((table for table in self.pres.tables if table.key == self.page.section), None)
            shown = self.visible_columns(model, self.page) if model else []
            column = self.find("rows", ResultTable).cursor_column
            self.set_sort(shown[column] if column < len(shown) else column)

    def action_filter(self):
        if self.find("content", ContentSwitcher).current == "tablepane":
            self.find("filter", Input).focus()

    def action_drawer(self):
        if self.find("content", ContentSwitcher).current != "tablepane":
            return
        table = self.find("rows", ResultTable)
        self.page.cursor = table.cursor_row
        self.page.detail = None if self.page.detail is not None else (table.cursor_row if self.rows else None)
        self.paint_table()

    @on(Input.Changed, "#filter")
    def filter_changed(self, event):
        if self.page.kind == "result" and event.value != self.page.filter_text:
            self.page.filter_text = event.value
            self.page.detail = None
            self.page.cursor = 0
            self.paint_table()

    @on(Select.Changed, "#section")
    def section_changed(self, event):
        if self.page.kind == "result" and isinstance(event.value, str) and event.value in {table.key for table in self.pres.tables} \
                and event.value != self.page.section:
            self.page.section = event.value
            self.page.sort_column = None
            self.page.detail = None
            self.page.cursor = 0
            self.paint_table()

    @on(OptionList.OptionSelected, "#drawer-actions")
    def drawer_action(self, event):
        argv, kind = self.drawer_actions.get(event.option.id, ((), ""))
        self.perform(argv, kind)

    def perform(self, argv, kind):
        if not argv:
            return
        if kind == "web":
            import webbrowser
            opened = bool(argv[1]) and webbrowser.open(argv[1])
            self.notify(_("Annonce ouverte dans le navigateur.") if opened else _("Navigateur indisponible : {url}", url=argv[1]), timeout=4)
            return
        if kind == "follow":
            self.toggle_follow(argv[1])
            return
        if kind == "copy":
            self.copy_to_clipboard(argv[1])
            self.notify(_("Copié : {text}", text=argv[1]), timeout=3)
        elif kind == "note":
            self.note_activity(argv)
        else:
            self.open_command(argv)

    def toggle_follow(self, identifier: str):
        data = self.news_reply.data if self.news_reply and isinstance(self.news_reply.data, dict) else {}
        entry = next((item for item in data.get("toutes") or [] if item.get("id") == identifier), None)
        if entry is None:
            return
        state = lodestone.toggle_follow(entry)
        self.notify(_("Suivi : {title}", title=entry["titre"]) if state else _("Plus suivi : {title}", title=entry["titre"]), timeout=3)
        self.presentation_cache = None
        if self.page.kind == "result":
            self.render_page()

    @work(group="notes")
    async def note_activity(self, argv):
        """Manual notes stay on the current checklist, which is re-read right after (no navigation)."""
        warning = needs_confirmation(argv)
        if warning:
            accepted = await self.push_screen_wait(ConfirmCommand(argv, command_text(argv), warning))
            if not accepted:
                return
        reply = await tui.ask_guide(list(argv))
        self.notify((reply.lines[0] if reply.lines else _("Note enregistrée.")) if reply.ok
                    else _("Échec : {reason}", reason=reply.lines[0] if reply.lines else _("pas de réponse")),
                    severity="information" if reply.ok else "error", timeout=5)
        page = self.page
        if reply.ok and page.kind == "result" and page.argv and (page.argv[0] in CHECKLIST_MODES or page.argv[:1] in (("liste",), ("nettoyage",), ("farmgils",), ("farmdonjon",))):
            page.argv = reload_argv(page.argv)   # relire l'état de la page, jamais rejouer sa commande d'origine
            self.load(page)

    # ----------------------------------------------------------------- fiches and text

    def paint_fiche(self):
        page = self.page
        text = self.find("fiche-text")
        markdown = self.find("fiche-md", Markdown)
        links = self.find("fiche-links", OptionList)
        links.clear_options()
        self.fiche_actions = {}
        if not page.replies:
            text.display, markdown.display, links.display = True, False, False
            text.update(Text(_("Aucune réponse.")))
            return
        if page.claude and page.replies[0].extra.get("prompt"):
            # ChatGPT prompt: shown as plain text (exactly what is copied), never rendered as Markdown.
            text.display, markdown.display = True, False
            body = Text()
            body.append_text(self.pres.summary)
            body.append("\n\n" + page.replies[0].extra["prompt"])
            text.update(self.tx(body))
        elif page.claude:
            text.display, markdown.display = True, page.replies[0].ok
            text.update(self.tx(self.pres.summary if not page.replies[0].ok else self.pres.summary))
            if page.replies[0].ok:
                markdown.update("\n".join(page.replies[0].lines) or _("Réponse vide."))
            else:
                text.update(Text(page.replies[0].lines[0], style="#f6c96b"))
        elif self.pres.body is not None:
            text.display, markdown.display = True, False
            text.update(self.tx(self.pres.body))
        else:
            text.display, markdown.display = True, False
            body = Text()
            for index, reply in enumerate(page.replies):
                if len(page.replies) > 1:
                    body.append(("\n" if index else "") + f"▌ {reply.command}\n", style="bold #b48cff")
                body.append_text(tui.render(reply.lines or [_("Aucune donnée renvoyée.")]))
                body.append("\n")
            text.update(self.tx(body))
        options = []
        for label, argv, kind in self.pres.links:
            key = f"f{len(options)}"
            self.fiche_actions[key] = (argv, kind)
            glyph = "⌖ " if kind == "map" else "✎ " if kind == "note" else "⧉ " if kind == "copy" else "› "
            options.append(Option(self.tx(Text(glyph + label)), id=key))
        links.display = bool(options)
        links.add_options(options)
        self.find("fiche-scroll", VerticalScroll).scroll_to(y=page.scroll, animate=False)

    @on(OptionList.OptionSelected, "#fiche-links")
    def fiche_link(self, event):
        argv, kind = self.fiche_actions.get(event.option.id, ((), ""))
        self.page.scroll = self.find("fiche-scroll", VerticalScroll).scroll_y
        self.perform(argv, kind)

    # ----------------------------------------------------------------- dashboard

    def refresh_dashboard(self, force: bool = False):
        if self.home_loading or not self.link:
            self.paint_dashboard()
            return
        if not force and self.home and all(time.time() - stamp < 30 for __, stamp in self.home.values()):
            self.paint_dashboard()
            return
        self.home_loading = True
        self.load_dashboard(self.link)

    @work(group="dashboard")
    async def load_dashboard(self, link):
        try:
            for key, __, argv in DASHBOARD:
                if key in LOCAL_CARDS:
                    continue
                if link != self.link:
                    return
                async with self.request_lock:
                    reply = await tui.ask_guide(list(argv))
                if link != self.link:
                    return
                if reply.ok or key not in self.home:
                    self.home[key] = (reply, time.time())
                else:
                    # Échec : on garde l'ancienne carte mais on note l'essai, sinon `tick` relance l'accueil en boucle (audit du 30/11).
                    self.home[key] = (self.home[key][0], time.time())
                if self.page.kind == "dashboard" and self.alive:
                    self.paint_card(key)
        finally:
            self.home_loading = False
            if self.page.kind == "dashboard" and self.alive:
                self.paint_dashboard()

    def paint_dashboard(self):
        for key, *__ in DASHBOARD:
            self.paint_card(key)
        favorites = self.find("favorites", OptionList)
        favorites.clear_options()
        self.library_actions = {}
        entries = [(argv, "★ ") for argv in self.favorites[:6]]
        recent = [page for page in reversed(self.history) if page.argv and page.argv not in self.favorites][:6]
        entries += [(page.argv, "↺ ") for page in recent]
        options = []
        for index, (argv, glyph) in enumerate(entries):
            key = f"h{index}"
            self.library_actions[key] = argv
            view = view_for(argv)
            options.append(Option(Text(glyph + (view.label if view and view.key == " ".join(argv) else command_text(argv))), id=key))
        if not options:
            options = [Option(Text(_("Ctrl+D sur une page la garde ici · Ctrl+K pour tout chercher"), style="#8d86a3"), disabled=True)]
        favorites.add_options(options)

    def paint_news_card(self, card, key: str):
        reply = self.news_reply
        data = reply.data if reply and isinstance(reply.data, dict) else None
        if data is None:
            card.set_body(Text(_("Lecture du Lodestone…") if self.news_loading else _("Lodestone injoignable et aucune copie en cache."),
                               style="#8d86a3"))
            return
        follows = lodestone.followed()
        body = Text()
        if key == "evenements-ffxiv":
            items = (data.get("enCours") or []) + [item for item in data.get("aVenir") or [] if item.get("type") in {"evenement", "mogmog"}]
            for item in items[:5]:
                glyph, colour = NEWS_GLYPHS.get(item.get("type"), ("•", "#8d86a3"))
                body.append(f"{glyph} ", style=colour)
                body.append(("★ " if item.get("id") in follows else "") + str(item.get("titre")), style="bold" if item.get("etat") == "en cours" else "")
                body.append(f"\n   {item.get('quand')}\n", style="#ff8fc8" if item.get("etat") == "en cours" else "#8d86a3")
            if not items:
                body.append(_("Aucun événement en cours ou annoncé dans le Lodestone."), style="#8d86a3")
        else:
            items = [item for item in (data.get("maintenances") or []) + (data.get("aVenir") or [])
                     if item.get("type") in {"maintenance", "live", "mise-a-jour"} or item.get("type") == "actualite"]
            seen, agenda = set(), []
            for item in sorted(items, key=lambda item: item.get("debut") or "9"):
                if item["id"] not in seen:
                    seen.add(item["id"])
                    agenda.append(item)
            for item in agenda[:4]:
                glyph, colour = NEWS_GLYPHS.get(item.get("type"), ("•", "#8d86a3"))
                body.append(f"{glyph} ", style=colour)
                body.append(str(item.get("titre")))
                body.append(f"\n   {item.get('quand')}\n", style="#8d86a3")
            if not agenda:
                body.append(_("Rien d’annoncé pour l’instant."), style="#8d86a3")
        stamp = parse_time(data.get("actualise"))
        age = lodestone.until_text(min(stamp, datetime.now(timezone.utc)), datetime.now(timezone.utc)) if stamp else ""
        meta = _("Lodestone officiel · {age}", age=age) if age else _("Lodestone officiel")
        body.rstrip()
        card.set_body(self.tx(body), meta)

    def paint_card(self, key: str):
        card = self.main_screen.query_one(f"#card-{key}", Card)
        if key == "reprendre":
            page = self.resumable()
            body = Text()
            if page is None:
                body.append(_("Ta dernière quête, ton dernier objet ou ta dernière collection apparaîtront ici."), style="#8d86a3")
            else:
                body.append(page.title, style="bold")
                body.append("\n" + _("{command} · il y a {age}", command=command_text(page.argv), age=self.age(page.stamp)), style="#8d86a3")
                state = [_("filtre « {filter} »", filter=page.filter_text) if page.filter_text else "",
                         _("ligne ouverte") if page.detail is not None else ""]
                if any(state):
                    body.append("\n" + _("retrouvé avec {state}", state=", ".join(part for part in state if part)), style="#8d86a3")
                body.append("\n" + _("› clic pour reprendre"), style="#c7a6ff")
            card.set_body(self.tx(body))
            return
        if key in LOCAL_CARDS:
            self.paint_news_card(card, key)
            return
        reply, stamp = self.home.get(key, (None, 0))
        meta = ""
        if stamp and (not self.link or time.time() - stamp > 60):
            meta = _("relevé il y a {age}", age=self.age(stamp)) + ("" if self.link else " · " + _("hors ligne"))
        if reply is None:
            card.set_body(Text(_("Lecture…") if self.home_loading and self.link else
                               _("Données indisponibles : le jeu n’est pas connecté.") if not self.link else "—", style="#8d86a3"), meta)
            return
        if not reply.ok:
            card.set_body(Text(reply.lines[0] if reply.lines else _("Indisponible."), style="#f6c96b"), meta)
            return
        data = reply.data
        body = Text()
        if key == "echeances" and isinstance(data, list):
            for item in data[:5]:
                if isinstance(item, dict):
                    moment = parse_time(item.get("utc")) or parse_time(item.get("local"))
                    soon = moment is not None and (moment - datetime.now(timezone.utc)).total_seconds() < 3600
                    name = re.sub(r"^(?:" + "|".join(map(re.escape, i18n.forms("Remise à zéro"))) + r")\s+", "", str(item.get("nom") or "—"))
                    body.append(f"{until(moment):<12}", style="bold #ff8fc8" if soon else "bold")
                    body.append(f" {name[:1].upper()}{name[1:]}")
                    body.append(f" · {local_short(moment)}\n", style="#8d86a3")
        elif key in {"jour", "semaine"} and isinstance(data, list):
            items = [item for item in data if isinstance(item, dict)]
            done = sum(item.get("etat") in {"fait", "en attente"} for item in items)
            counted = sum(item.get("etat") != "pas encore disponible" for item in items)
            body.append_text(bar(done, counted, 14))
            body.append(f"  {done}/{counted}\n", style="bold")
            open_items = sorted((item for item in items if item.get("etat") in {"à faire", "en cours", "à vérifier"}),
                                key=lambda item: STATES.get(item.get("etat"), (9,))[0])
            for item in open_items[:4]:
                __, glyph, colour = STATES.get(item.get("etat"), (2, "?", "#7fd9e8"))
                body.append(f"{glyph} ", style=colour)
                body.append(f"{item.get('nom', '—')}\n")
            if not open_items:
                body.append(_("Tout est fait pour cette période ✓"), style="#8fe3a9")
        elif key == "alertes":
            items = [item for item in data if isinstance(item, dict)] if isinstance(data, list) else []
            if not items:
                body.append(_("Rien à signaler ✓"), style="#8fe3a9")
            for item in items[:5]:
                body.append("▲ ", style="#ff8fc8")
                body.append(f"{item.get('title', '')}", style="bold")
                body.append(f" — {item.get('text', '')}\n")
        elif key == "objectifs":
            items = [item for item in data if isinstance(item, dict)] if isinstance(data, list) else []
            if not items:
                body.append(_("Aucun objectif. Ajoute-en un : suivi ajoute gils 5000000"), style="#8d86a3")
            for item in items[:5]:
                label = str(item.get("label") or "")
                current, target = item.get("current"), item.get("target")
                if isinstance(current, (int, float)) and isinstance(target, (int, float)) and target:
                    body.append_text(bar(current, target, 8))
                    body.append(f"  {label}\n")
                else:
                    body.append(("✓ " if item.get("reached") else "• ") + label + "\n")
        elif key == "portefeuille" and isinstance(data, list):
            items = [item for item in data if isinstance(item, dict) and isinstance(item.get("quantite"), int)]
            gil = next((item for item in items if item.get("objet") == 1), None)
            if gil:
                body.append(_("{amount} gils", amount=display(gil["quantite"])) + "\n", style="bold #f6c96b")
            # Closest to their cap first: these are the ones to spend.
            capped = sorted((item for item in items if item.get("objet") != 1 and item.get("plafond") and item["quantite"] > 0),
                            key=lambda item: -item["quantite"] / item["plafond"])
            for item in capped[:4]:
                body.append_text(bar(item["quantite"], item["plafond"], 8))
                body.append(f"  {item.get('nom')}\n")
            if not items:
                body.append(_("Portefeuille non lu."), style="#8d86a3")
        elif key == "equipement" and isinstance(data, dict) and "pieces" in data:
            pieces = [piece for piece in data["pieces"] if isinstance(piece, dict)]
            body.append(_("Niveau d’objet {level}", level=data.get("niveauObjetMoyen")), style="bold")
            body.append(f" · {data.get('fiabilite')}\n", style="#8d86a3")
            upgradable = [piece for piece in pieces if piece.get("ameliorationsTotal")]
            ready = [piece for piece in upgradable if any(item.get("assez") for item in piece.get("ameliorations") or [] if isinstance(item, dict))]
            free = sum(int(piece.get("emplacementsLibres") or 0) for piece in pieces)
            if upgradable:
                body.append(_("{n} pièce(s) améliorable(s)", n=len(upgradable)), style="#8fe3a9")
                body.append(" · " + (_("{n} prête(s)", n=len(ready)) if ready else _("composants manquants")) + "\n", style="#8d86a3")
            else:
                body.append(_("Aucune amélioration connue pour tes pièces") + "\n", style="#8d86a3")
            if free:
                body.append(_("{n} emplacement(s) de matéria libre(s)", n=free), style="#f6c96b")
        elif key == "autour" and isinstance(data, dict) and "categories" in data:
            cats = data["categories"]
            body.append(f"{data.get('zone')}", style="bold")
            body.append(f" · {data.get('extension') or ''}\n", style="#8d86a3")
            for label, done, total in ((_("Quêtes"), (cats.get("quetes") or {}).get("terminees"), (cats.get("quetes") or {}).get("total")),
                                       (_("Vents"), (cats.get("vents") or {}).get("obtenus"), (cats.get("vents") or {}).get("total")),
                                       (_("Panoramas"), (cats.get("panoramas") or {}).get("vus"), (cats.get("panoramas") or {}).get("total"))):
                if total:
                    if done is None:
                        body.append(_("non lu").ljust(16), style="#8d86a3")
                    else:
                        body.append_text(bar(done, total, 8))
                    body.append(f"  {label}\n")
            blue = (cats.get("quetes") or {}).get("bleuesRestantes")
            if blue:
                body.append(_("{n} quête(s) bleue(s) restante(s)", n=blue), style="#6fb6ff")
        elif key == "zone" and isinstance(data, dict) and "vents" in data:
            winds = [wind for wind in data.get("vents") or [] if isinstance(wind, dict)]
            got = sum(bool(wind.get("obtenu")) for wind in winds)
            body.append(f"{data.get('zone') or '—'}", style="bold")
            body.append(f" · {data.get('extension') or ''}\n", style="#8d86a3")
            if data.get("volDebloque"):
                body.append(_("Vol débloqué ✓"), style="#8fe3a9")
            else:
                body.append_text(bar(got, len(winds), 14))
                body.append(f"  {got}/{len(winds)}\n", style="bold")
                body.append(_("{n} vent(s) ou quête(s) manquant(s) · clic pour les voir", n=len(winds) - got), style="#8d86a3")
        elif key == "zone":
            body.append(reply.lines[0] if reply.lines else _("Pas de vol dans cette zone."), style="#8d86a3")
        else:
            doc = document(reply)
            entries = [display_cell(row.cells[0]) for section in doc.sections for row in section.rows][:5]
            for entry in entries or reply.lines[:4]:
                body.append(f"• {entry}\n")
        body.rstrip()  # in place
        card.set_body(self.tx(body if body.plain else Text("—")), meta)

    @on(OptionList.OptionSelected, "#favorites")
    def favorite_selected(self, event):
        if argv := self.library_actions.get(event.option.id):
            self.open_command(argv)

    # ----------------------------------------------------------------- library pages

    def paint_library(self):
        page = self.page
        widget = self.find("library", OptionList)
        widget.clear_options()
        self.library_actions = {}
        options = []

        def add(label, action=None, style=""):
            key = f"l{len(options)}"
            if action is not None:
                self.library_actions[key] = action
            options.append(Option(Text(label, style=style), id=key, disabled=action is None))

        if page.library == "help":
            add(_("Raccourcis"), style="bold #b48cff")
            for keys, what in (("Ctrl+K", _("rechercher une quête, un objet, une monture, une commande…")),
                               (self.marker_binding.upper(), _("effacer les marqueurs du guide sur la carte (bouton ✕ Marqueurs)")),
                               ("Alt+← / Alt+→", _("retour / avancer (filtres, tri et position conservés)")),
                               ("Alt+1…9", _("onglets de l’espace courant")), ("Entrée", _("ouvrir la fiche de la ligne ; Échap la ferme")),
                               ("Ctrl+F / Ctrl+S", _("filtrer / trier la colonne du curseur")), ("F5", _("actualiser")),
                               ("Ctrl+D", _("garder la page en favori (accueil)")), ("F6", _("saisir une commande ou une question")),
                               ("Ctrl+B", _("menu des espaces")), ("Ctrl+H", _("historique de navigation"))):
                add(f"  {keys:<14} {what}")
            for space in SPACES[1:]:
                add(f"{space.glyph} {space.label}", style="bold #b48cff")
                for key in space.tabs:
                    view = VIEW_BY_KEY[key]
                    add(f"  {tab_label(key):<22} {view.command.help}  ·  {key}", lambda argv=view.argv: self.open_command(argv))
            add(_("Fiches (Ctrl+K ou saisie)"), style="bold #b48cff")
            for name in ("quete", "objet", "suite", "objectif", "butin", "prix", "liquidite", "vendeur", "investissement", "activite"):
                add(f"  {COMMANDS[name].usage:<40} {COMMANDS[name].help}")
        elif page.library == "history":
            for item in reversed(self.history):
                add(("Claude · " if item.claude else "") + (self.page_title(item) or item.text) + (f"  ·  {command_text(item.argv)}" if item.argv else ""),
                    lambda item=item: self.go(item))
            if not options:
                add(_("Aucune page ouverte pendant cette session."), style="#8d86a3")
        widget.add_options(options)
        if options:
            widget.highlighted = next((index for index, option in enumerate(options) if not option.disabled), None)

    @on(OptionList.OptionSelected, "#library")
    def library_selected(self, event):
        action = self.library_actions.get(event.option.id)
        if callable(action):
            action()

    # ----------------------------------------------------------------- input, buttons, settings

    def handle_input(self, text: str):
        key = normalize(text)
        if key in {"/aide", "/help", "aide", "help", "?"}:
            self.action_help()
        elif key in {"/accueil", "accueil"}:
            self.open_space("accueil")
        elif key in {"/historique"}:
            self.action_history()
        elif key in {"/reglages", "/parametres"}:
            self.open_settings()
        elif key in {"/clear", "/effacer"}:
            self.action_clear_history()
        elif key in {"/quit", "/exit"}:
            self.exit()
        elif key in {"/ia off", "/ia on"}:
            self.use_claude = key.endswith("on")
            self.notify(_("Claude activé.") if self.use_claude else _("Claude désactivé : les questions donnent un prompt ChatGPT à copier."))
        else:
            words = tui.split_words(text)
            if words and normalize(words[0]) in COMMANDS:
                self.open_command(tuple(tui.plan_for(text).attempts[0]), confirmed=False)
            else:
                self.open_text(text)

    @on(Input.Submitted, "#prompt")
    def prompt_sent(self, event):
        text = event.value.strip()
        if text:
            event.input.remember(text)
            event.input.value = ""
            self.handle_input(text)

    @on(Button.Pressed)
    def button_pressed(self, event):
        button = event.button
        if button.has_class("tab"):
            self.open_view_key(button.name)
        elif button.id == "clear-markers":
            self.action_clear_markers()
        elif button.id == "markers-info" and self.last_markers:
            self.go(self.last_markers["page"])
        elif button.id == "search":
            self.action_search()
        elif button.id == "refresh":
            self.action_refresh()
        elif button.id == "back":
            self.action_back()
        elif button.id == "forward":
            self.action_forward()
        elif button.id == "pin":
            self.action_favorite()
        elif button.id == "raw":
            self.page.raw = not self.page.raw
            self.render_page()
        elif button.id == "save-settings":
            self.save_settings()
        elif button.id == "copy-page":
            self.action_copy_page()
        elif button.id and button.id.startswith("pbtn-") and button.id in getattr(self, "page_buttons", {}):
            argv, kind = self.page_buttons[button.id]
            self.perform(argv, kind)

    @staticmethod
    def plain(value) -> str:
        return (value.plain if isinstance(value, Text) else str(value if value is not None else "")).strip()

    def page_text(self, page: Page | None = None) -> str:
        """What « ⧉ Copier » puts in the clipboard: everything important the page shows, as plain text.
        Home: every card. Tables: the summary and every row of every table (not only the first lines).
        Fiches: the composed fiche. ChatGPT prompts: the prompt as is. Each block starts with its command."""
        page = page or self.page
        if page.kind == "dashboard":
            blocks = []
            for key in self.home_order():
                card = self.main_screen.query_one(f"#card-{key}", Card)
                title = _(next((title for card_key, title, *__ in DASHBOARD if card_key == key), key))
                body = self.plain(card.query_one(".card-body").render())
                if body:
                    blocks.append(f"## {title}\n{body}")
            return _("FFXIV — tableau de bord (Guide FFXIV Terminal)") + "\n\n" + "\n\n".join(blocks)
        parts = []
        for reply in page.replies:
            prompt = reply.extra.get("prompt") if isinstance(getattr(reply, "extra", None), dict) else None
            if prompt:
                parts.append(prompt)
                continue
            command = " ".join(reply.argv) if reply.argv else reply.command or (" ".join(page.argv) if page.argv else "")
            parts.append(f"$ ffxiv-guide {command}" if command else _("Question : {text}", text=page.text))
        pres = self.pres if page is self.page and self.pres is not None else self.presentation_for(page)
        if pres.kind == "table" and pres.tables:
            summary = self.plain(pres.summary)
            if summary:
                parts.append(summary)
            for table in pres.tables:
                lines = [f"## {table.title}", " | ".join(table.columns)]
                lines += [" | ".join(self.plain(cell) for cell in item.cells) for item in table.rows]
                parts.append("\n".join(lines))
        elif pres.body is not None:
            # The composed fiche, then the guide's own text (some facts are only there: where the item is kept…).
            parts.append(self.plain(pres.body))
            for reply in page.replies:
                if reply.lines:
                    parts.append(_("— Texte du guide —") + "\n" + "\n".join(str(line) for line in reply.lines))
        else:
            for reply in page.replies:
                if not (isinstance(getattr(reply, "extra", None), dict) and reply.extra.get("prompt")):
                    parts.append("\n".join(str(line) for line in reply.lines))
        return "\n\n".join(part for part in parts if part).strip()

    def action_copy_page(self):
        text = self.page_text() if self.page.kind in ("result", "dashboard") else ""
        if not text:
            self.notify(_("Rien à copier sur cette page."), timeout=3)
            return
        self.copy_to_clipboard(text)
        self.notify(_("Copié : {n} ligne(s) de la page, prêtes à coller.", n=text.count(chr(10)) + 1), timeout=4)

    def action_favorite(self):
        page = self.page
        if not page.argv or page.argv[0] not in COMMANDS:
            self.notify(_("Ouvre une page du guide pour la garder en favori."))
            return
        picks = read_favorites()
        removed = page.argv in picks
        picks = [pick for pick in picks if pick != page.argv] if removed else [page.argv, *picks]
        try:
            write_favorites(picks[:100])
        except OSError:
            self.notify(_("Impossible d’enregistrer les favoris."), severity="error")
            return
        self.favorites = picks[:100]
        self.find("pin", Button).label = "☆" if removed else "★"
        self.notify(_("Favori retiré.") if removed else _("Favori ajouté à l’accueil."))

    def module_order(self) -> list[tuple[str, bool]]:
        visible = self.home_order()
        return [(key, True) for key in visible] + [(key, False) for key in DASHBOARD_KEYS if key not in visible]

    def paint_modules(self, order: list[tuple[str, bool]] | None = None, highlight: int | None = None):
        self.module_draft = order if order is not None else getattr(self, "module_draft", None) or self.module_order()
        titles = {key: _(title) for key, title, *__ in DASHBOARD}
        widget = self.find("set-modules", OptionList)
        current = widget.highlighted if highlight is None else highlight
        widget.clear_options()
        widget.add_options([Option(self.tx(Text(("[x] " if shown else "[ ] ") + titles[key], style="" if shown else "#8d86a3")), id=key)
                            for key, shown in self.module_draft])
        if current is not None:
            widget.highlighted = min(current, len(self.module_draft) - 1)

    @on(OptionList.OptionSelected, "#set-modules")
    def module_toggled(self, event):
        draft = list(self.module_draft)
        index = event.option_index
        key, shown = draft[index]
        draft[index] = (key, not shown)
        self.paint_modules(draft, index)

    def on_key(self, event):
        modules = self.find("set-modules", OptionList)
        if self.focused is modules and event.key in {"alt+up", "alt+down"} and modules.highlighted is not None:
            draft = list(self.module_draft)
            index = modules.highlighted
            target = index - 1 if event.key == "alt+up" else index + 1
            if 0 <= target < len(draft):
                draft[index], draft[target] = draft[target], draft[index]
                self.paint_modules(draft, target)
            event.stop()

    def save_settings(self):
        values = paths.settings()
        try:
            minutes = max(1, min(60, int(self.find("set-refresh", Input).value or "3")))
        except ValueError:
            minutes = 3
        values.update({
            "theme": self.find("set-theme", Select).value,
            "densite": self.find("set-density", Select).value,
            "raccourci_marqueurs": self.find("set-key", Input).value.strip().lower() or "f8",
            "actualisation_minutes": minutes,
            "anti_spoiler": self.find("set-spoiler", Switch).value,
            "ascii": self.find("set-ascii", Switch).value,
            "langue": self.find("set-language", Select).value,
            "accueil": [key for key, shown in getattr(self, "module_draft", None) or self.module_order() if shown],
            "accueil_connus": list(DASHBOARD_KEYS),
            "assistant": "claude" if self.find("set-claude", Switch).value else "chatgpt",
        })
        try:
            paths.save_settings(values)
        except OSError as error:
            self.find("settings-note").update(Text(_("Impossible d’enregistrer : {error}", error=error), style="#ff8f8f"))
            return
        changed = i18n.normalize(str(self.options.get("langue") or "")) != values["langue"]
        self.options = settings()
        self.use_claude = self.find("set-claude", Switch).value
        i18n.forget()
        if changed:
            # Answers kept in memory are in the previous language: the next ones come in the new one.
            self.session_cache.clear()
            self.home.clear()
            self.presentation_cache = None
        self.apply_options()
        self.apply_texts()
        self.module_draft = None
        self.render_page()
        self.find("settings-note").update(Text(_("Enregistré dans {path}.", path=paths.config_dir() / "config.json"), style="#8fe3a9"))


__all__ = ["Cockpit", "Page", "display_cell", "sort_key", "until", "bar"]
