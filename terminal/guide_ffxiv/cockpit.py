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
import re
import time
from collections import OrderedDict
from dataclasses import dataclass, field
from datetime import datetime, timezone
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
    from . import __version__, diagnostic, paths, search, tui
    from .commands import (COMMANDS, SPACES, SPACE_BY_KEY, VIEW_BY_KEY, completions, fiche_actions, needs_confirmation,
                           normalize, space_of, tab_label, view_for)
    from .cockpit_data import COORDINATES, IDENTIFIER, document, map_points
    from .cockpit_widgets import CommandForm, ConfirmCommand, Prompt, ResultTable
except ImportError:  # run as a plain script
    import diagnostic
    import paths
    import search
    import tui
    from commands import (COMMANDS, SPACES, SPACE_BY_KEY, VIEW_BY_KEY, completions, fiche_actions, needs_confirmation,
                          normalize, space_of, tab_label, view_for)
    from cockpit_data import COORDINATES, IDENTIFIER, document, map_points
    from cockpit_widgets import CommandForm, ConfirmCommand, Prompt, ResultTable
    __version__ = "1.0.0"


MAX_HISTORY = 80
MAX_CACHE = 64
CHECKLIST_MODES = {"quotidien", "hebdo", "priorites"}
POINT_MODES = {"carte", "chasse"}
FICHE_MODES = {"quete", "objet", "activite", "suivi"}

# Activity states, in the order a player wants to see them, with a glyph and a colour.
STATES = {
    "à faire": (0, "●", "#f6c96b"), "en cours": (1, "◐", "#c7a6ff"), "à lancer": (1, "▸", "#ffb27a"),
    "à vérifier": (2, "?", "#7fd9e8"), "en attente": (3, "⧗", "#8ab8ff"), "répétable": (4, "∞", "#7fe0cf"),
    "fait": (5, "✓", "#8fe3a9"), "pas encore disponible": (6, "⊘", "#6b7a8c"),
}
THEMES = {"violet": "Violet", "jade": "Jade", "rose": "Rose", "azur": "Azur"}
DEFAULT_SETTINGS = {"theme": "violet", "densite": "compacte", "raccourci_marqueurs": "f8", "actualisation_minutes": 3}


# --------------------------------------------------------------------------- small helpers


def display_cell(value) -> str:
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


def sort_key(value):
    if isinstance(value, Text):
        value = value.plain
    if isinstance(value, (float, int)) and not isinstance(value, bool):
        return (0, value)
    if value in (None, "", "—"):
        return (2, 0)
    number = re.fullmatch(r"[\d\s  ]+", str(value))
    if number:
        return (0, int(re.sub(r"\D", "", str(value))))
    return (1, normalize(str(value)))


def parse_time(value) -> datetime | None:
    if not isinstance(value, str):
        return None
    try:
        moment = datetime.fromisoformat(value)
    except ValueError:
        return None
    return moment if moment.tzinfo else moment.replace(tzinfo=timezone.utc)


def until(moment: datetime | None) -> str:
    """"dans 2 h 10", "dans 3 j 1 h", "dans 45 min" — or "maintenant" once passed."""
    if moment is None:
        return "—"
    seconds = int((moment - datetime.now(timezone.utc)).total_seconds())
    if seconds <= 0:
        return "maintenant"
    days, rest = divmod(seconds, 86400)
    hours, rest = divmod(rest, 3600)
    minutes = rest // 60
    if days:
        return f"dans {days} j {hours} h"
    if hours:
        return f"dans {hours} h {minutes:02d}"
    return f"dans {max(minutes, 1)} min"


def bar(done: float, total: float, width: int = 12) -> Text:
    """A progress bar with the percentage, e.g. ███████░░░░░ 58 %."""
    ratio = 0.0 if total <= 0 else max(0.0, min(1.0, done / total))
    filled = round(ratio * width)
    text = Text("█" * filled, style="#b48cff")
    text.append("░" * (width - filled), style="#3a3550")
    text.append(f" {round(ratio * 100):>3} %", style="#d8d0f0")
    return text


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


@dataclass
class TRow:
    """One table row, already shaped for the screen, with its fiche and actions."""

    cells: list
    title: str
    details: list[str]
    actions: list[tuple[str, tuple[str, ...], str]]
    sort: list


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
            yield DiscoveryHit(Text("★ " + command_text(argv)), self._open(argv), help="Favori")
        for space in SPACES[1:]:
            for key in space.tabs[:2]:
                view = VIEW_BY_KEY[key]
                yield DiscoveryHit(Text(f"{space.glyph} {view.label}"), self._open(view.argv), help=view.command.help)
        if not search.NAMES.available():
            yield DiscoveryHit(Text("Construire l’index des noms (recherche de quêtes, objets, montures…)"),
                               self._open(("cache", "construire")), help="cache construire · en arrière-plan")

    async def search(self, query):
        hits = search.command_hits(query)
        for argv in self.app.favorites:
            if normalize(query) in normalize(command_text(argv)):
                hits.append(search.Hit(1.0, "★ " + command_text(argv), "Favori", argv))
        if search.NAMES.available():
            hits.extend(await asyncio.to_thread(search.NAMES.search, query))
        hits.extend(search.fallback_hits(query))
        for hit in sorted(hits, key=lambda item: -item.score)[:40]:
            yield Hit(hit.score, Text(hit.label), self._open(hit.argv), text=hit.label, help=hit.detail)


# --------------------------------------------------------------------------- dashboard cards


class Card(Vertical):
    """A dashboard tile: title, live body, opens its view on click."""

    def __init__(self, key: str, title: str, argv: tuple[str, ...], **kwargs):
        super().__init__(id=f"card-{key}", classes="card", **kwargs)
        self.key = key
        self.heading = title
        self.argv = argv

    def compose(self) -> ComposeResult:
        yield Static(Text(self.heading), classes="card-title")
        yield Static("", classes="card-body")

    def set_body(self, body, meta: str = "") -> None:
        title = Text(self.heading, style="bold")
        if meta:
            title.append("  " + meta, style="#7d8aa3")
        self.query_one(".card-title", Static).update(title)
        self.query_one(".card-body", Static).update(body)

    def on_click(self) -> None:
        if self.argv:
            self.app.open_command(self.argv)


DASHBOARD = (
    ("echeances", "Échéances", ("reset",)),
    ("jour", "Aujourd’hui", ("quotidien",)),
    ("semaine", "Cette semaine", ("hebdo",)),
    ("alertes", "Alertes", ("alertes",)),
    ("objectifs", "Objectifs", ("suivi",)),
    ("journal", "Quêtes en cours", ("journal",)),
)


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
    #meta { width: 1fr; color: $muted; }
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
        self.page = Page("dashboard", "Tableau de bord")
        self.back_stack: list[Page] = []
        self.forward_stack: list[Page] = []
        self.history: list[Page] = []
        self.space_last: dict[str, Page] = {}
        self.favorites = read_favorites()
        self.use_claude = True
        self.request_lock = asyncio.Lock()
        self.session_cache: OrderedDict[tuple, tuple] = OrderedDict()
        self.home: dict[str, tuple] = {}            # dashboard card → (reply, stamp)
        self.home_loading = False
        self.link = None
        self.identity: dict = {}
        self.stale_dll = False
        self.profile = None
        self.profile_loading = False
        self.profile_checked = 0.0
        self.character = None
        self.rows: list[TRow] = []                  # rows shown in the table (after filter and sort)
        self.sections: dict[str, tuple] = {}         # section key → (reply index, title, rows)
        self.drawer_actions: dict[str, tuple] = {}
        self.fiche_actions: dict[str, tuple] = {}
        self.library_actions: dict[str, object] = {}
        self.clearing_markers = False
        self.marker_binding = ""
        self.size_class = ""

    # ----------------------------------------------------------------- layout

    def compose(self) -> ComposeResult:
        with Horizontal(id="topbar"):
            yield Static("◆ ff14", id="brand")
            yield Static("Vérification de Dalamud…", id="status")
            yield Button("⌕ Rechercher", id="search", tooltip="Quêtes, objets, montures, commandes · Ctrl+K")
            yield Button("✕ Marqueurs", id="clear-markers", tooltip="Efface les marqueurs posés par le guide sur la carte du jeu")
            yield Button("⟳", id="refresh", tooltip="Actualiser · F5")
        yield Static("", id="banner")
        with Horizontal(id="body"):
            yield OptionList(*(Option(f"{space.glyph}  {space.label}", id=space.key) for space in SPACES), id="rail")
            with Vertical(id="desk"):
                with HorizontalScroll(id="tabbar"):
                    for space in SPACES:
                        with Horizontal(classes="tabs", id=f"tabs-{space.key}"):
                            for index, key in enumerate(space.tabs):
                                yield Button(tab_label(key), name=key, classes="tab",
                                             tooltip=f"{VIEW_BY_KEY[key].command.help}" + (f" · Alt+{index + 1}" if index < 9 else ""))
                with Horizontal(id="crumbs"):
                    yield Button("‹", id="back", tooltip="Retour · Alt+←")
                    yield Button("›", id="forward", tooltip="Avancer · Alt+→")
                    yield Static("", id="title")
                    yield Static("", id="meta")
                    yield Button("☆", id="pin", tooltip="Favori · Ctrl+D")
                    yield Button("Texte", id="raw", tooltip="Réponse brute du guide")
                with ContentSwitcher(id="content", initial="dashboard"):
                    with VerticalScroll(id="dashboard"):
                        with Grid(id="cards"):
                            for key, title, argv in DASHBOARD:
                                yield Card(key, title, argv)
                        with Vertical(id="favorites-card", classes="card"):
                            yield Static(Text("Favoris et récents", style="bold"), classes="card-title")
                            yield OptionList(id="favorites")
                    with Vertical(id="tablepane"):
                        yield Static("", id="summary")
                        with Horizontal(id="tools"):
                            yield Select([], id="section", prompt="Section", allow_blank=True)
                            yield Input(placeholder="Filtrer · Ctrl+F", id="filter")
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
                            yield Static("Questions libres avec Claude", classes="label")
                            yield Switch(value=True, id="set-claude")
                        with Horizontal(classes="row"):
                            yield Static("Couleur d’accent", classes="label")
                            yield Select([(label, key) for key, label in THEMES.items()], id="set-theme", allow_blank=False,
                                         value=self.options["theme"] if self.options["theme"] in THEMES else "violet")
                        with Horizontal(classes="row"):
                            yield Static("Densité", classes="label")
                            yield Select([("Compacte", "compacte"), ("Confortable", "confort")], id="set-density", allow_blank=False,
                                         value="confort" if self.options["densite"] == "confort" else "compacte")
                        with Horizontal(classes="row"):
                            yield Static("Touche « Effacer les marqueurs »", classes="label")
                            yield Input(str(self.options["raccourci_marqueurs"]), id="set-key", placeholder="f8, ctrl+e…")
                        with Horizontal(classes="row"):
                            yield Static("Actualisation de l’accueil (minutes)", classes="label")
                            yield Input(str(self.options["actualisation_minutes"]), id="set-refresh", type="integer")
                        with Horizontal(classes="row"):
                            yield Button("Enregistrer", id="save-settings", variant="primary")
                        yield Static("", id="settings-note")
        yield Prompt(completions())
        yield Footer()

    def find(self, name, cls=Static):
        return self.query_one(f"#{name}", cls)

    def on_mount(self):
        self.apply_options()
        self.apply_size(self.size.width, self.size.height)
        self.update_connection()
        self.render_page()
        self.find("prompt", Prompt).focus()
        self.set_interval(3, self.update_connection)
        self.set_interval(1, self.tick)

    def on_resize(self, event):
        if self.is_mounted:
            self.apply_size(event.size.width, event.size.height)

    def apply_size(self, width, height):
        self.screen.set_class(width < 110, "narrow")
        self.screen.set_class(width < 76, "tiny")
        self.screen.set_class(height < 26, "short")
        rail = self.find("rail", OptionList)
        size_class = "tiny" if width < 76 else "narrow" if width < 110 else "wide"
        if size_class != self.size_class:
            # The rail shows glyphs only when space is tight (options are replaced in place: no remount).
            highlighted = rail.highlighted
            rail.clear_options()
            rail.add_options([Option(space.glyph if size_class == "narrow" else f"{space.glyph}  {space.label}", id=space.key)
                              for space in SPACES])
            rail.highlighted = highlighted
            self.size_class = size_class
        if self.page.kind == "result" and self.find("content", ContentSwitcher).current == "tablepane":
            self.paint_table()

    def apply_options(self):
        theme = self.options.get("theme", "violet")
        for key in THEMES:
            self.screen.set_class(theme == key and key != "violet", f"theme-{key}")
        self.screen.set_class(self.options.get("densite") == "confort", "confort")
        key = str(self.options.get("raccourci_marqueurs") or "f8").strip().lower()
        if key != self.marker_binding:
            try:
                self.bind(key, "clear_markers", description="Effacer marqueurs", show=True)
                self.marker_binding = key
            except Exception:  # noqa: BLE001 - an invalid key name must not break the app
                self.bind("f8", "clear_markers", description="Effacer marqueurs", show=True)
                self.marker_binding = "f8"
        self.find("clear-markers", Button).tooltip = (
            f"Efface les marqueurs posés par le guide sur la carte du jeu · {self.marker_binding.upper()}")

    # ----------------------------------------------------------------- connection and status

    def update_connection(self):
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
                self.profile_checked = 0.0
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
                self.notify(f"Personnage changé : {character}.")
            self.character = character
            self.profile = reply
            self.show_status()
            self.show_banner()
            if self.page.kind == "dashboard" and reply.ok:
                self.refresh_dashboard()
        finally:
            self.profile_loading = False

    def show_status(self):
        line = Text()
        if not self.link:
            line.append("● Hors ligne", style="#ff8f8f")
            line.append(" · lance FFXIV et active Guide FFXIV Terminal", style="#8d86a3")
        elif self.profile is None:
            line.append("● Connexion…", style="#f6c96b")
        elif not self.profile.ok:
            line.append("● Personnage indisponible", style="#f6c96b")
        else:
            line.append("● Connecté", style="#8fe3a9")
            info = self.profile.data if isinstance(self.profile.data, dict) else {}
            if info.get("personnage"):
                line.append(" · " + str(info["personnage"]), style="bold")
            if info.get("job"):
                line.append(f" · {info['job']} {info.get('niveau', '')}".rstrip())
            if info.get("zone"):
                line.append(" · " + str(info["zone"]), style="#c7a6ff")
        self.find("status").update(line)

    def show_banner(self, text: str = "", info: bool = False):
        banner = self.find("banner")
        if not text and self.link and self.stale_dll:
            text = ("Une nouvelle version du plugin est installée mais le jeu utilise encore l’ancienne : "
                    "/xlplugins → désactive puis réactive Guide FFXIV Terminal.")
        banner.update(Text(text))
        banner.set_class(bool(text), "-on")
        banner.set_class(info, "-info")

    def tick(self):
        """Every second: live countdowns only (no request)."""
        if self.page.kind == "dashboard":
            self.paint_card("echeances")
        if self.page.kind == "dashboard" and self.link and self.profile and self.profile.ok and not self.home_loading:
            minutes = max(1, int(self.options.get("actualisation_minutes") or 3))
            stamps = [stamp for _, stamp in self.home.values()]
            if not stamps or time.time() - min(stamps) > minutes * 60:
                self.refresh_dashboard()

    # ----------------------------------------------------------------- navigation

    def go(self, page: Page, *, push: bool = True):
        """Shows a page; the current one goes to the back stack with its state (filter, sort, row, scroll)."""
        self.save_state()
        if push and page is not self.page:
            self.back_stack.append(self.page)
            del self.back_stack[:-50]
            self.forward_stack.clear()
        self.page = page
        space = self.space_for(page)
        if space:
            self.space_last[space] = page
        self.render_page()

    def space_for(self, page: Page) -> str:
        if page.kind == "dashboard":
            return "accueil"
        if page.kind == "settings" or page.library == "help":
            return "reglages"
        if page.library in {"history", "favorites"}:
            return "suivi"
        found = space_of(page.argv) if page.argv else None
        return found.key if found else ""

    def save_state(self):
        page = self.page
        if page.kind == "result":
            table = self.find("rows", ResultTable)
            page.cursor = table.cursor_row
            page.scroll = table.scroll_y
        elif page.kind == "dashboard":
            page.scroll = self.find("dashboard", VerticalScroll).scroll_y

    def action_back(self):
        if self.page.detail is not None:
            self.page.detail = None
            self.render_page()
            return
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

    def open_space(self, key: str):
        """Coming back to a space reopens the page left there, exactly as it was."""
        if key == "accueil":
            self.go(self.space_last.get("accueil") or Page("dashboard", "Tableau de bord"))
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
        self.go(Page("library", "Aide et raccourcis", library="help"))

    def action_history(self):
        self.go(Page("library", "Historique de navigation", library="history"))

    def open_settings(self):
        self.go(Page("settings", "Réglages du terminal"))

    def action_clear_history(self):
        self.history.clear()
        prompt = self.find("prompt", Prompt)
        prompt.history.clear()
        prompt.position = 0
        if self.page.library == "history":
            self.render_page()
        self.notify("Historique effacé.")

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
        page = Page("result", title, argv, loading=True)
        self.go(page)
        self.load(page)

    def open_text(self, text: str):
        page = Page("result", text[:60], text=text, loading=True)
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
                    plan, replies, page.claude = await tui.answer(page.text, use_claude)
                    page.title = "Claude" if page.claude else plan.label
                    if not page.claude and len(replies) == 1 and replies[0].argv:
                        page.argv = tuple(replies[0].argv)
                page.replies = list(replies)
                page.stamp = time.time()
                page.cached = False
                page.link = link
                for reply in page.replies:
                    if reply.ok and reply.argv and link and COMMANDS.get(reply.argv[0]) and COMMANDS[reply.argv[0]].kind != "local":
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
        if page is self.page:
            self.render_page()
        if page.argv[:1] == ("cache",) and page.replies and isinstance(page.replies[0].data, dict):
            job = page.replies[0].data.get("job") or {}
            if job.get("enCours") and page is self.page:
                self.set_timer(1.5, lambda: self.page is page and self.load(page))

    def remember(self, page: Page):
        if page not in self.history:
            self.history.append(page)
            del self.history[:-MAX_HISTORY]

    def action_refresh(self):
        page = self.page
        if page.kind == "dashboard":
            self.profile_checked = 0.0
            self.update_connection()
            self.refresh_dashboard(force=True)
        elif page.kind == "result" and not page.loading:
            if page.argv[:1] == ("cache",):
                page.argv = ("cache", "statut")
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
        button.label = "✕ Effacement…"
        button.add_class("-busy")
        self.clear_markers()

    @work(group="markers")
    async def clear_markers(self):
        """Runs `carte efface` and reports only what the plugin confirmed."""
        try:
            if not self.link:
                self.notify("Plugin déconnecté : les marqueurs n’ont pas été effacés.", severity="error", timeout=6)
                return
            reply = await tui.ask_guide(["carte", "efface"])
            if reply.ok:
                self.notify("Marqueurs du guide effacés (confirmé par le plugin). Tes autres marqueurs ne sont pas touchés.",
                            title="Carte du jeu", timeout=4)
            else:
                self.notify("Échec : " + (reply.lines[0] if reply.lines else "pas de réponse du plugin."),
                            severity="error", title="Marqueurs non effacés", timeout=8)
        finally:
            self.clearing_markers = False
            button = self.find("clear-markers", Button)
            button.label = "✕ Marqueurs"
            button.remove_class("-busy")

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
        for tab in self.query(".tab"):
            tab.set_class(tab.name == current_key, "-active")
            if tab.name == current_key and tab.parent and tab.parent.display:
                self.call_after_refresh(lambda tab=tab: tab.scroll_visible(animate=False))
        self.find("tabbar", HorizontalScroll).display = space_key not in ("", "accueil")
        self.find("back", Button).disabled = not (self.back_stack or page.detail is not None)
        self.find("forward", Button).disabled = not self.forward_stack
        self.find("title").update(Text(page.title))
        self.find("meta").update(self.meta_text(page))
        pin = self.find("pin", Button)
        pin.display = bool(page.argv and page.argv[0] in COMMANDS)
        pin.label = "★" if page.argv in self.favorites else "☆"
        raw = self.find("raw", Button)
        raw.display = page.kind == "result" and bool(page.replies) and not page.claude
        raw.label = "Vue" if page.raw else "Texte"

        switcher = self.find("content", ContentSwitcher)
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
        elif page.loading and not page.replies:
            switcher.current = "loadingpane"
            self.find("loading-text").update(Text(("Claude consulte le guide… " if not page.argv else "Lecture du jeu… ")
                                                  + (command_text(page.argv) if page.argv else page.text)))
        else:
            kind = self.presentation(page)
            if kind in {"checklist", "points", "table"}:
                switcher.current = "tablepane"
                self.paint_table()
            else:
                switcher.current = "fichepane"
                self.paint_fiche()

    def meta_text(self, page: Page) -> Text:
        meta = Text()
        if page.kind != "result":
            return meta
        if page.loading:
            meta.append("chargement…", style="#f6c96b")
            return meta
        errors = sum(not reply.ok for reply in page.replies)
        source = "Claude" if page.claude else "Guide"
        if errors and errors == len(page.replies):
            meta.append("erreur", style="#ff8f8f")
        else:
            meta.append(source, style="#8fe3a9" if not page.cached else "#f6c96b")
        if page.cached:
            meta.append(f" · copie de session, jeu hors ligne · il y a {self.age(page.stamp)}", style="#f6c96b")
        elif page.stamp:
            meta.append(f" · il y a {self.age(page.stamp)}", style="#8d86a3")
        if page.argv:
            meta.append("  " + command_text(page.argv), style="#5e5874")
        return meta

    @staticmethod
    def age(stamp: float) -> str:
        seconds = max(0, int(time.time() - stamp))
        return f"{seconds} s" if seconds < 60 else f"{seconds // 60} min" if seconds < 3600 else f"{seconds // 3600} h"

    def presentation(self, page: Page) -> str:
        if page.claude or not page.replies:
            return "text"
        reply = page.replies[0]
        mode = (reply.argv or page.argv or ("",))[0]
        if page.raw or not reply.ok:
            return "text"
        if mode in CHECKLIST_MODES and isinstance(reply.data, list) and reply.data:
            return "checklist"
        if mode in POINT_MODES and map_points(reply):
            return "points"
        if mode in FICHE_MODES or len(page.replies) > 1:
            return "fiche"
        if any(document(item).sections for item in page.replies):
            return "table"
        return "text"

    # ----------------------------------------------------------------- tables

    def build_rows(self, page: Page) -> tuple[str, list[str], list[TRow], str]:
        """Rows for the current page: (summary, column titles, rows, section key)."""
        reply = page.replies[0]
        kind = self.presentation(page)
        summary = reply.lines[0] if reply.lines else ""
        if kind == "checklist":
            rows = []
            for item in reply.data:
                if not isinstance(item, dict):
                    continue
                state = str(item.get("etat") or "à vérifier")
                order, glyph, colour = STATES.get(state, (2, "?", "#7fd9e8"))
                moment = parse_time(item.get("reset"))
                deadline = until(moment) if moment else (str(item.get("resetLocal") or "—").split(" (")[0])
                details = [f"État : {state} · {item.get('fiabilite') or ''}".rstrip(" ·"),
                           *(f"{label} : {item[key]}" for key, label in (
                               ("progression", "Où tu en es"), ("compteur", "Compteur"), ("resetLocal", "Remise à zéro"),
                               ("gain", "Gain"), ("commentFaire", "Comment"), ("deblocage", "Déblocage"),
                               ("eligibilite", "Éligibilité"), ("lieu", "Lieu"), ("limite", "Limite")) if item.get(key))]
                rows.append(TRow([Text(glyph, style=colour), str(item.get("nom") or "—"), str(item.get("progression") or ""),
                                  str(item.get("compteur") or ""), deadline],
                                 str(item.get("nom") or "—"), details,
                                 fiche_actions("activite", str(item.get("cle") or "")),
                                 [order, normalize(str(item.get("nom") or "")), "", item.get("compteur") or "", moment.timestamp() if moment else 9e12]))
            done = sum(1 for item in reply.data if isinstance(item, dict) and item.get("etat") in {"fait", "en attente"})
            counted = sum(1 for item in reply.data if isinstance(item, dict) and item.get("etat") != "pas encore disponible")
            return summary, ["", "Activité", "Où tu en es", "Compteur", "Échéance"], rows, ""
        if kind == "points":
            section = map_points(reply)
            announced = re.search(r"(\d+)\s+point", summary)
            shown = len(section.rows)
            data = reply.data if isinstance(reply.data, dict) else {}
            placed = data.get("places") if isinstance(data.get("places"), int) else (int(announced.group(1)) if announced else None)
            if placed is not None and placed != shown:
                summary = f"⚠ Le plugin annonce {placed} point(s) mais {shown} sont lus ici. " + summary
            rows = []
            for row in section.rows:
                name, zone, coords = row.cells
                actions = [("Copier les coordonnées", ("copy", f"{name} — {zone} ({coords})"), "copy")]
                if page.argv and page.argv[0] in POINT_MODES:
                    actions.append(("Marquer à nouveau ces points", page.argv, "map"))
                actions.append(("Effacer les marqueurs du guide", ("carte", "efface"), "map"))
                rows.append(TRow([name, zone, coords], name, [f"{name} — {zone} ({coords})"], actions,
                                 [normalize(name), normalize(zone), coords]))
            return summary, ["Point", "Zone", "Coordonnées"], rows, ""
        # Generic tables (economy, collections…): one section at a time.
        self.sections = {}
        for index, item in enumerate(page.replies):
            for sub, section in enumerate(document(item).sections):
                self.sections[f"{index}:{sub}"] = (index, section)
        if page.section not in self.sections:
            page.section = next(iter(self.sections), "")
        if not page.section:
            return summary, [], [], ""
        index, section = self.sections[page.section]
        summary = page.replies[index].lines[0] if page.replies[index].lines else summary
        columns = list(section.columns)
        progress = self.progress_columns(columns)
        if progress:
            columns.append("Progression")
        rows = []
        for row in section.rows:
            cells = [display_cell(value) for value in row.cells]
            if progress:
                done, total = (row.cells[progress[0]], row.cells[progress[1]])
                cells.append(bar(float(done), float(total), 10) if isinstance(done, (int, float)) and isinstance(total, (int, float)) and total else "")
            actions = []
            if row.open:
                actions.append((f"Ouvrir : {COMMANDS[row.open[0]].label}", row.open, "open"))
            if row.marker:
                actions.append(("Marquer sur la carte du jeu", row.marker, "map"))
            details = list(row.details) or [f"{label} : {display_cell(value)}" for label, value in zip(section.columns, row.cells)]
            rows.append(TRow(cells, display_cell(row.cells[0]), details, actions,
                             [sort_key(value)[1] if sort_key(value)[0] == 0 else sort_key(value)[1] for value in row.cells]
                             + ([float(row.cells[progress[0]]) / float(row.cells[progress[1]]) if progress and isinstance(row.cells[progress[1]], (int, float)) and row.cells[progress[1]] else 0] if progress else [])))
        return summary, columns, rows, page.section

    @staticmethod
    def progress_columns(columns: list[str]) -> tuple[int, int] | None:
        lowered = [normalize(column) for column in columns]
        if "total" not in lowered:
            return None
        total = lowered.index("total")
        for name in ("obtenus", "termines", "debloques", "faites", "possedes"):
            if name in lowered:
                return lowered.index(name), total
        return None

    def paint_table(self):
        page = self.page
        summary, columns, rows, _ = self.build_rows(page)
        # Section picker (generic tables only).
        picker = self.find("section", Select)
        options = [(Text(f"{section.title} ({len(section.rows)})"), key) for key, (index, section) in self.sections.items()] \
            if self.presentation(page) == "table" else []
        picker.display = len(options) > 1
        if options:
            with picker.prevent(Select.Changed):
                picker.set_options(options)
                picker.value = page.section
        filter_box = self.find("filter", Input)
        if filter_box.value != page.filter_text:
            with filter_box.prevent(Input.Changed):
                filter_box.value = page.filter_text
        # Filter and sort.
        words = normalize(page.filter_text).split()
        if words:
            rows = [row for row in rows if all(word in normalize(" ".join(
                cell.plain if isinstance(cell, Text) else str(cell) for cell in row.cells) + " " + " ".join(row.details)) for word in words)]
        if page.sort_column is not None and page.sort_column < len(columns):
            column = page.sort_column
            rows.sort(key=lambda row: (row.sort[column] if column < len(row.sort) else "") if not isinstance(
                row.sort[column] if column < len(row.sort) else "", str) else (1, row.sort[column]), reverse=page.reverse)
        self.rows = rows
        head = Text(summary)
        if self.presentation(page) == "checklist":
            data = page.replies[0].data
            done = sum(1 for item in data if isinstance(item, dict) and item.get("etat") in {"fait", "en attente"})
            counted = sum(1 for item in data if isinstance(item, dict) and item.get("etat") != "pas encore disponible")
            head = bar(done, counted, 16)
            head.append(f"  {done}/{counted} faites ou en attente", style="bold")
            head.append("  ·  " + summary.split(" · ", 1)[-1] if " · " in summary else "", style="#8d86a3")
        self.find("summary").update(head)
        # Table, sized to the space really available (no horizontal scrolling).
        table = self.find("rows", ResultTable)
        table.clear(columns=True)
        drawer_open = page.detail is not None
        available = self.find("desk", Vertical).size.width or self.size.width
        if drawer_open and not self.screen.has_class("tiny"):
            available -= (34 if self.screen.has_class("narrow") else 44) + 1
        available = max(30, available - 2 * len(columns) - 2)
        widths = []
        for index, title in enumerate(columns):
            values = [row.cells[index] for row in rows[:400] if index < len(row.cells)]
            longest = max([Text(title).cell_len] + [(value.cell_len if isinstance(value, Text) else Text(str(value)).cell_len) for value in values])
            widths.append(min(longest, 60))
        while sum(widths) > available and max(widths) > 8:
            widest = widths.index(max(widths))
            widths[widest] -= 1
        for index, title in enumerate(columns):
            label = Text(title)
            if page.sort_column == index:
                label.append(" ↓" if page.reverse else " ↑", style="#ff8fc8")
            table.add_column(label, width=widths[index])
        for row in rows:
            table.add_row(*[cell if isinstance(cell, Text) else Text(str(cell), overflow="ellipsis", no_wrap=True) for cell in row.cells])
        if not rows:
            table.add_row(*([Text("Aucune ligne" if not words else "Aucune correspondance pour ce filtre", style="#8d86a3")]
                            + [Text("")] * (len(columns) - 1))) if columns else None
        elif page.cursor:
            table.move_cursor(row=min(page.cursor, len(rows) - 1), animate=False)
        if page.scroll:
            self.call_after_refresh(lambda: table.scroll_to(y=page.scroll, animate=False))
        self.paint_drawer()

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
        self.find("drawer-body").update(tui.render(row.details or ["Aucun détail supplémentaire."]))
        options = []
        for index, (label, argv, kind) in enumerate(row.actions):
            key = f"a{index}"
            self.drawer_actions[key] = (argv, kind)
            options.append(Option(Text(("⌖ " if kind == "map" else "⧉ " if kind == "copy" else "✎ " if kind == "note" else "› ") + label), id=key))
        actions.add_options(options)

    @on(DataTable.RowSelected, "#rows")
    def row_selected(self, event):
        if 0 <= event.cursor_row < len(self.rows):
            self.page.detail = event.cursor_row
            self.page.cursor = event.cursor_row
            self.paint_table()
            if self.rows[event.cursor_row].actions:
                self.find("drawer-actions", OptionList).focus()

    @on(DataTable.RowHighlighted, "#rows")
    def row_highlighted(self, event):
        # When the drawer is open, it follows the cursor (fast browsing without extra keys).
        if self.page.detail is not None and 0 <= event.cursor_row < len(self.rows) and event.cursor_row != self.page.detail:
            self.page.detail = event.cursor_row
            self.page.cursor = event.cursor_row
            self.paint_drawer()

    @on(DataTable.HeaderSelected, "#rows")
    def header_selected(self, event):
        self.set_sort(event.column_index)

    def set_sort(self, column: int):
        page = self.page
        page.reverse = not page.reverse if page.sort_column == column else False
        page.sort_column = column
        page.detail = None
        self.paint_table()

    def action_sort(self):
        if self.find("content", ContentSwitcher).current == "tablepane":
            self.set_sort(self.find("rows", ResultTable).cursor_column)

    def action_filter(self):
        if self.find("content", ContentSwitcher).current == "tablepane":
            self.find("filter", Input).focus()

    def action_drawer(self):
        if self.find("content", ContentSwitcher).current != "tablepane":
            return
        table = self.find("rows", ResultTable)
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
        if self.page.kind == "result" and isinstance(event.value, str) and event.value in self.sections and event.value != self.page.section:
            self.page.section = event.value
            self.page.sort_column = None
            self.page.detail = None
            self.page.cursor = 0
            self.paint_table()

    @on(OptionList.OptionSelected, "#drawer-actions")
    def drawer_action(self, event):
        argv, kind = self.drawer_actions.get(event.option.id, ((), ""))
        self.run_action(argv, kind)

    def run_action(self, argv, kind):
        if not argv:
            return
        if kind == "copy":
            self.copy_to_clipboard(argv[1])
            self.notify(f"Copié : {argv[1]}", timeout=3)
        elif kind == "note":
            self.note_activity(argv)
        else:
            self.open_command(argv)

    @work(group="notes")
    async def note_activity(self, argv):
        """Manual notes stay on the current checklist, which is re-read right after (no navigation)."""
        warning = needs_confirmation(argv)
        if warning:
            accepted = await self.push_screen_wait(ConfirmCommand(argv, command_text(argv), warning))
            if not accepted:
                return
        reply = await tui.ask_guide(list(argv))
        self.notify((reply.lines[0] if reply.lines else "Note enregistrée.") if reply.ok
                    else "Échec : " + (reply.lines[0] if reply.lines else "pas de réponse"),
                    severity="information" if reply.ok else "error", timeout=5)
        if reply.ok and self.page.kind == "result" and self.page.argv and self.page.argv[0] in CHECKLIST_MODES:
            self.load(self.page)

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
            text.update(Text("Aucune réponse."))
            return
        if page.claude:
            text.display, markdown.display = False, True
            markdown.update("\n".join(page.replies[0].lines) or "Réponse vide.")
        else:
            text.display, markdown.display = True, False
            body = Text()
            for index, reply in enumerate(page.replies):
                if len(page.replies) > 1:
                    body.append(("\n" if index else "") + f"▌ {reply.command}\n", style="bold #b48cff")
                body.append_text(tui.render(reply.lines or ["Aucune donnée renvoyée."]))
                body.append("\n")
            text.update(body)
        options = []
        for label, argv, kind in self.fiche_links(page):
            key = f"f{len(options)}"
            self.fiche_actions[key] = (argv, kind)
            glyph = "⌖ " if kind == "map" else "✎ " if kind == "note" else "› "
            options.append(Option(Text(glyph + label), id=key))
        links.display = bool(options)
        links.add_options(options)
        self.find("fiche-scroll", VerticalScroll).scroll_to(y=page.scroll, animate=False)

    def fiche_links(self, page: Page) -> list[tuple[str, tuple[str, ...], str]]:
        """Related things and actions of a fiche, from structured data first, else from the ids in the text."""
        reply = page.replies[0]
        if not reply.ok or page.claude:
            return []
        mode = (reply.argv or page.argv or ("",))[0]
        data = reply.data if isinstance(reply.data, dict) else {}
        first = reply.lines[0] if reply.lines else ""
        identifier = str(data.get("id") or "") or (IDENTIFIER.search(first).group("id") if IDENTIFIER.search(first) else "")
        name = str(data.get("nom") or IDENTIFIER.sub("", first).split(" — ")[0].strip(" :"))
        links: list[tuple[str, tuple[str, ...], str]] = []
        seen = set()

        def add(label, argv, kind="open"):
            if argv not in seen and argv != page.argv:
                seen.add(argv)
                links.append((label, argv, kind))

        for key, command, title in (("prerequis", "quete", "Prérequis"), ("suite", "quete", "Suite"),
                                    ("objets", "objet", "Objet demandé"), ("recompenses", "objet", "Récompense"),
                                    ("quetes", "quete", "Quête liée")):
            for item in data.get(key) or []:
                if isinstance(item, dict) and item.get("id"):
                    state = f" · {item['etat']}" if item.get("etat") else ""
                    owned = f" · possédé {item['possede']}" if item.get("possede") is not None else ""
                    add(f"{title} : {item.get('nom', item['id'])}{state}{owned}", (command, str(item["id"])))
        if not data:
            for section in document(reply).sections:
                for row in section.rows:
                    if row.open and row.open[1:] != (identifier,):
                        add(f"{COMMANDS[row.open[0]].label} : {display_cell(row.cells[0])}", row.open)
        if mode in {"quete", "objet"} and identifier:
            for label, argv, kind in fiche_actions(mode, identifier, name):
                add(label, argv, kind)
        return links

    @on(OptionList.OptionSelected, "#fiche-links")
    def fiche_link(self, event):
        argv, kind = self.fiche_actions.get(event.option.id, ((), ""))
        self.page.scroll = self.find("fiche-scroll", VerticalScroll).scroll_y
        self.run_action(argv, kind)

    # ----------------------------------------------------------------- dashboard

    def refresh_dashboard(self, force: bool = False):
        if self.home_loading or not self.link:
            self.paint_dashboard()
            return
        if not force and self.home and all(time.time() - stamp < 30 for _, stamp in self.home.values()):
            self.paint_dashboard()
            return
        self.home_loading = True
        self.load_dashboard(self.link)

    @work(group="dashboard")
    async def load_dashboard(self, link):
        try:
            for key, _, argv in DASHBOARD:
                if link != self.link:
                    return
                async with self.request_lock:
                    reply = await tui.ask_guide(list(argv))
                if link != self.link:
                    return
                if reply.ok or key not in self.home:
                    self.home[key] = (reply, time.time())
                if self.page.kind == "dashboard":
                    self.paint_card(key)
        finally:
            self.home_loading = False
            if self.page.kind == "dashboard":
                self.paint_dashboard()

    def paint_dashboard(self):
        for key, _, _ in DASHBOARD:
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
            options = [Option(Text("Ctrl+D sur une page la garde ici · Ctrl+K pour tout chercher", style="#8d86a3"), disabled=True)]
        favorites.add_options(options)

    def paint_card(self, key: str):
        card = self.query_one(f"#card-{key}", Card)
        reply, stamp = self.home.get(key, (None, 0))
        meta = ""
        if stamp and (not self.link or time.time() - stamp > 60):
            meta = f"relevé il y a {self.age(stamp)}" + ("" if self.link else " · hors ligne")
        if reply is None:
            card.set_body(Text("Lecture…" if self.home_loading and self.link else
                               "Données indisponibles : le jeu n’est pas connecté." if not self.link else "—", style="#8d86a3"), meta)
            return
        if not reply.ok:
            card.set_body(Text(reply.lines[0] if reply.lines else "Indisponible.", style="#f6c96b"), meta)
            return
        data = reply.data
        body = Text()
        if key == "echeances" and isinstance(data, list):
            for item in data[:5]:
                if isinstance(item, dict):
                    moment = parse_time(item.get("utc")) or parse_time(item.get("local"))
                    local = moment.astimezone().strftime("%a %H:%M") if moment else ""
                    body.append(f"{until(moment):>13}", style="bold #ff8fc8" if moment and (moment - datetime.now(timezone.utc)).total_seconds() < 3600 else "bold")
                    body.append(f"  {item.get('nom', '—')}", style="#e6e1f2")
                    body.append(f"  {local}\n", style="#8d86a3")
        elif key in {"jour", "semaine"} and isinstance(data, list):
            items = [item for item in data if isinstance(item, dict)]
            done = sum(item.get("etat") in {"fait", "en attente"} for item in items)
            counted = sum(item.get("etat") != "pas encore disponible" for item in items)
            body.append_text(bar(done, counted, 14))
            body.append(f"  {done}/{counted}\n", style="bold")
            open_items = sorted((item for item in items if item.get("etat") in {"à faire", "en cours", "à vérifier"}),
                                key=lambda item: STATES.get(item.get("etat"), (9,))[0])
            for item in open_items[:4]:
                _, glyph, colour = STATES.get(item.get("etat"), (2, "?", "#7fd9e8"))
                body.append(f"{glyph} ", style=colour)
                body.append(f"{item.get('nom', '—')}\n")
            if not open_items:
                body.append("Tout est fait pour cette période ✓", style="#8fe3a9")
        elif key == "alertes":
            items = [item for item in data if isinstance(item, dict)] if isinstance(data, list) else []
            if not items:
                body.append("Rien à signaler ✓", style="#8fe3a9")
            for item in items[:5]:
                body.append("▲ ", style="#ff8fc8")
                body.append(f"{item.get('title', '')}", style="bold")
                body.append(f" — {item.get('text', '')}\n")
        elif key == "objectifs":
            items = [item for item in data if isinstance(item, dict)] if isinstance(data, list) else []
            if not items:
                body.append("Aucun objectif. Ajoute-en un : suivi ajoute gils 5000000", style="#8d86a3")
            for item in items[:5]:
                label = str(item.get("label") or "")
                current, target = item.get("current"), item.get("target")
                if isinstance(current, (int, float)) and isinstance(target, (int, float)) and target:
                    body.append_text(bar(current, target, 8))
                    body.append(f"  {label}\n")
                else:
                    body.append(("✓ " if item.get("reached") else "• ") + label + "\n")
        else:
            doc = document(reply)
            entries = [display_cell(row.cells[0]) for section in doc.sections for row in section.rows][:5]
            for entry in entries or reply.lines[:4]:
                body.append(f"• {entry}\n")
        body.rstrip()  # in place
        card.set_body(body if body.plain else Text("—"), meta)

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
            add("Raccourcis", style="bold #b48cff")
            for keys, what in (("Ctrl+K", "rechercher une quête, un objet, une monture, une commande…"),
                               (self.marker_binding.upper(), "effacer les marqueurs du guide sur la carte (bouton ✕ Marqueurs)"),
                               ("Alt+← / Alt+→", "retour / avancer (filtres, tri et position conservés)"),
                               ("Alt+1…9", "onglets de l’espace courant"), ("Entrée", "ouvrir la fiche de la ligne ; Échap la ferme"),
                               ("Ctrl+F / Ctrl+S", "filtrer / trier la colonne du curseur"), ("F5", "actualiser"),
                               ("Ctrl+D", "garder la page en favori (accueil)"), ("F6", "saisir une commande ou une question"),
                               ("Ctrl+B", "menu des espaces"), ("Ctrl+H", "historique de navigation")):
                add(f"  {keys:<14} {what}")
            for space in SPACES[1:]:
                add(f"{space.glyph} {space.label}", style="bold #b48cff")
                for key in space.tabs:
                    view = VIEW_BY_KEY[key]
                    add(f"  {tab_label(key):<22} {view.command.help}  ·  {key}", lambda argv=view.argv: self.open_command(argv))
            add("Fiches (Ctrl+K ou saisie)", style="bold #b48cff")
            for name in ("quete", "objet", "suite", "objectif", "butin", "prix", "liquidite", "vendeur", "investissement", "activite"):
                add(f"  {COMMANDS[name].usage:<40} {COMMANDS[name].help}")
        elif page.library == "history":
            for item in reversed(self.history):
                add(("Claude · " if item.claude else "") + (item.title or item.text) + (f"  ·  {command_text(item.argv)}" if item.argv else ""),
                    lambda item=item: self.go(item))
            if not options:
                add("Aucune page ouverte pendant cette session.", style="#8d86a3")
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
            self.notify("Claude activé." if self.use_claude else "Claude désactivé.")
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

    def action_favorite(self):
        page = self.page
        if not page.argv or page.argv[0] not in COMMANDS:
            self.notify("Ouvre une page du guide pour la garder en favori.")
            return
        picks = read_favorites()
        removed = page.argv in picks
        picks = [pick for pick in picks if pick != page.argv] if removed else [page.argv, *picks]
        try:
            write_favorites(picks[:100])
        except OSError:
            self.notify("Impossible d’enregistrer les favoris.", severity="error")
            return
        self.favorites = picks[:100]
        self.find("pin", Button).label = "☆" if removed else "★"
        self.notify("Favori retiré." if removed else "Favori ajouté à l’accueil.")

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
        })
        try:
            paths.save_settings(values)
        except OSError as error:
            self.find("settings-note").update(Text(f"Impossible d’enregistrer : {error}", style="#ff8f8f"))
            return
        self.options = settings()
        self.use_claude = self.find("set-claude", Switch).value
        self.apply_options()
        self.find("settings-note").update(Text(f"Enregistré dans {paths.config_dir() / 'config.json'}.", style="#8fe3a9"))


__all__ = ["Cockpit", "Page", "display_cell", "sort_key", "until", "bar"]
