"""Interactive ff14 cockpit. The command line and the Dalamud protocol live separately."""

from __future__ import annotations

import asyncio
import json
import time
from collections import OrderedDict, deque
from dataclasses import dataclass, field, replace
from functools import partial
from pathlib import Path
from tempfile import NamedTemporaryFile

from rich.text import Text
from textual import on, work
from textual.app import App, ComposeResult
from textual.binding import Binding
from textual.containers import Horizontal, Vertical, VerticalScroll
from textual.widgets import Button, DataTable, Footer, Input, LoadingIndicator, Markdown, OptionList, Select, Static, Tree
from textual.widgets.option_list import Option

try:
    from . import __version__, diagnostic, paths, tui
    from .commands import COMMANDS, GROUPS, VIEWS, VIEW_BY_KEY, completions, normalize, sensitive, view_for
    from .cockpit_data import COORDINATES, document
    from .cockpit_widgets import CommandForm, ConfirmCommand, GuidePalette, Prompt, ResultTable
except ImportError:  # run as a plain script
    import diagnostic
    import paths
    import tui
    from commands import COMMANDS, GROUPS, VIEWS, VIEW_BY_KEY, completions, normalize, sensitive, view_for
    from cockpit_data import COORDINATES, document
    from cockpit_widgets import CommandForm, ConfirmCommand, GuidePalette, Prompt, ResultTable
    __version__ = "1.0.0"


MAX_HISTORY = 60
MAX_CACHE = 64
HOME_QUERIES = ("priorites", "reset", "journal")
HOME_LINKS = {
    "home-priorites": "priorites", "home-reset": "reset", "home-journal": "journal",
    "home-events": "evenements", "home-alerts": "alertes", "home-zone": "zone ici",
}
TITLE_FOR = {
    "home": "Tableau de bord", "help": "Aide et commandes", "history": "Historique du terminal",
    "favorites": "Favoris de commandes", "settings": "Réglages du terminal",
}


@dataclass
class Page:
    kind: str
    title: str
    text: str = ""
    argv: tuple[str, ...] = ()
    replies: list[tui.Reply] = field(default_factory=list)
    claude: bool = False
    loading: bool = False
    cached_at: float | None = None
    live_source: tuple | None = None
    section: str = ""
    result_index: int = 0
    filter_text: str = ""
    sort_column: int | None = None
    reverse: bool = False


def read_favorites():
    file = paths.config_dir() / "favoris-tui.json"
    try:
        values = json.loads(file.read_text(encoding="utf-8"))
        if isinstance(values, list):
            return [tuple(entry) for entry in values[:100] if isinstance(entry, list) and entry
                    and all(isinstance(arg, str) for arg in entry) and entry[0] in COMMANDS]
    except (OSError, ValueError):
        pass
    return []


def write_favorites(values):
    file = paths.config_dir() / "favoris-tui.json"
    file.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with NamedTemporaryFile(mode="w", encoding="utf-8", dir=file.parent, prefix=".favoris-", delete=False) as stream:
            temporary = Path(stream.name)
            json.dump(values, stream, ensure_ascii=False, indent=2)
        temporary.replace(file)
    finally:
        if temporary:
            temporary.unlink(missing_ok=True)


def display_cell(value):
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
    if isinstance(value, (float, int)):
        return (0, value)
    if value is None:
        return (2, 0)
    return (1, normalize(str(value)))


class Cockpit(App):
    TITLE = "ff14 · Guide FFXIV"
    COMMANDS = {GuidePalette}
    CSS = """
    Screen { background: #101720; color: #e1eaf1; }
    #status-bar { height: 2; background: #1c2a37; padding: 0 1; }
    #status-bar Button { width: 3; min-width: 3; height: 1; padding: 0; border: none; margin-right: 1;
                         background: #284455; color: #c4efeb; }
    #brand { width: 6; height: 1; color: #9be3de; text-style: bold; }
    #status { width: 1fr; height: 2; color: #c8d8e3; overflow: hidden hidden; }
    #body { height: 1fr; }
    #side { width: 29; height: 1fr; background: #141f2a; border-right: tall #283e4d; }
    #side-title { height: 2; padding: 0 1; color: #91aabd; content-align: left middle; }
    #nav { height: 1fr; padding: 0 1; background: #141f2a; }
    #nav > .tree--guides { color: #385263; }
    #nav > .tree--cursor { background: #284455; color: #e9fffd; }
    #desk { width: 1fr; height: 1fr; padding: 0 1; }
    #heading { height: 3; layout: horizontal; }
    #path { height: 1; color: #9cb4c6; }
    #title { height: 1; color: #eef6f9; text-style: bold; }
    #headline { width: 1fr; height: 2; margin-top: 1; }
    #heading Button { margin-top: 1; }
    .bar { height: 1; }
    .bar Button, #heading Button { min-width: 0; height: 1; border: none; padding: 0 1;
                                   margin-right: 1; background: #243747; color: #d8ebef; }
    Button:hover, .bar Button:hover, #heading Button:hover { background: #375769; }
    .bar Button:focus, #heading Button:focus { text-style: bold; background: #316068; color: #f0ffff; }
    #notice { height: auto; max-height: 2; color: #a4b9c8; }
    #notice.error { color: #ff9d9d; }
    #notice.busy { color: #f4d59a; }
    #home, #library, #result { height: 1fr; }
    #home { padding: 0 1; }
    #home-grid { height: auto; layout: horizontal; }
    .home-card { width: 1fr; min-height: 6; height: auto; padding: 0 1; margin: 0 1 1 0;
                 background: #192633; border-top: tall #385365; }
    .home-card Static { height: auto; color: #c7d9e3; min-height: 3; }
    .home-card Button { width: auto; min-width: 0; height: 1; padding: 0 1; border: none;
                        background: #2f4859; color: #ace6e0; margin-bottom: 1; }
    .home-card Button:hover, .home-card Button:focus { background: #396477; color: white; }
    #home-links { height: 2; }
    #library { background: #14212c; }
    #summary { height: auto; max-height: 2; color: #e2edf2; text-style: bold; }
    #result-controls { height: 3; }
    #section { width: 1fr; height: 3; }
    #filter { width: 1fr; height: 3; }
    Input { height: 3; border: round #385365; background: #162330; color: #eaf3f6; padding: 0 1; }
    Input:focus { border: round #78c4c3; }
    #rows { height: 1fr; background: #121d29; }
    #rows > .datatable--header { background: #2a4050; color: #e3f2f4; text-style: bold; }
    #rows > .datatable--cursor { background: #315c66; color: #f7ffff; }
    #rows > .datatable--odd-row { background: #182532; }
    #rows > .datatable--even-row { background: #14202c; }
    #result-text, #details { height: 1fr; background: #14212c; padding: 0 1; }
    #result-text Static, #result-text Markdown, #details Static { height: auto; }
    #details-actions { height: auto; }
    #details-title { height: auto; text-style: bold; color: #9be3de; }
    .coord { width: auto; min-width: 0; height: 1; border: none; padding: 0 1;
             background: #234a56; color: #a7f0e9; margin: 0 1 1 0; }
    #loading { height: 1fr; color: #97d9d1; }
    #actions { height: 1; }
    #prompt { margin: 0 1; border: round #547284; }
    Footer { height: 1; background: #1c2a37; }
    Screen.narrow #status-bar, Screen.narrow #status { height: 3; }
    Screen.narrow #desk { padding: 0 1; }
    Screen.narrow #side { width: 100%; border: none; }
    Screen.narrow #home-grid { layout: vertical; }
    Screen.narrow .home-card { margin-right: 0; }
    Screen.narrow #home { padding: 0; }
    Screen.narrow #brand { width: 5; }
    Screen.narrow #result-controls.filter-only, Screen.narrow #result-controls.filter-only #filter {
        height: 1; border: none;
    }
    Screen.tiny #heading { height: 2; }
    Screen.tiny #headline, Screen.tiny #heading Button { margin-top: 0; }
    Screen.tiny #prompt { margin: 0; }
    Screen.tiny #actions Button { margin-right: 0; }
    Screen.short #status-bar, Screen.short #status { height: 2; }
    Screen.short #prompt { height: 2; border: none; }
    Screen.short #notice { max-height: 1; }
    Screen.short Footer { display: none; }
    """
    BINDINGS = [
        Binding("ctrl+b", "menu", "Menus", priority=True),
        Binding("f6,ctrl+j", "prompt", "Commande", priority=True),
        Binding("f4,ctrl+h", "history", "Historique", priority=True),
        Binding("ctrl+d", "favorite", "Favori", show=False, priority=True),
        Binding("ctrl+f", "filter", "Filtrer", show=False, priority=True),
        Binding("ctrl+s", "sort", "Trier", show=False, priority=True),
        Binding("alt+left", "back", "Retour", show=False, priority=True),
        Binding("f2", "details", "Détails", show=False, priority=True),
        Binding("f5", "refresh_page", "Actualiser", show=False),
        Binding("f1", "help", "Aide", priority=True),
        Binding("ctrl+l", "clear_history", "Effacer historique", show=False),
        Binding("ctrl+q", "quit", "Quitter"),
    ]

    def __init__(self):
        super().__init__()
        self.page = Page("home", TITLE_FOR["home"])
        self.stack: deque[Page] = deque(maxlen=30)
        self.history: deque[Page] = deque(maxlen=MAX_HISTORY)
        self.history_epoch = 0
        self.request_lock = asyncio.Lock()
        self.favorites = read_favorites()
        self.use_claude = True
        self.side_open = True
        self.narrow_open = False
        self.narrow = False
        self.short = False
        self.table_rows = []
        self.picker_sections = {}
        self.documents = []
        self.detail = None
        self.raw = False
        self.visible_rows = False
        self.library_actions = {}
        self.home_data: dict[str, tui.Reply] = {}
        self.home_stamp = None
        self.home_loading = False
        self.home_reading = False
        self.cache = OrderedDict()
        self.link = None
        self.link_identity = {}
        self.stale_dll = False
        self.profile = None
        self.profile_loading = False
        self.profile_checked = 0.0
        self.character = None
        self.cache_checking = False
        self.detail_generation = 0

    def compose(self) -> ComposeResult:
        with Horizontal(id="status-bar"):
            yield Button("≡", id="menu-button", tooltip="Menus · Ctrl+B")
            yield Static("ff14", id="brand")
            yield Static("Vérification de Dalamud…", id="status", markup=False)
        with Horizontal(id="body"):
            with Vertical(id="side"):
                yield Static("NAVIGATION", id="side-title")
                yield Tree("Guide FFXIV", id="nav")
            with Vertical(id="desk"):
                with Horizontal(id="heading"):
                    with Vertical(id="headline"):
                        yield Static("", id="path", markup=False)
                        yield Static("", id="title", markup=False)
                    yield Button("Retour", id="back", tooltip="Alt+←")
                    yield Button("★", id="pin", tooltip="Favori · Ctrl+D")
                yield Static("", id="notice", markup=False)
                with VerticalScroll(id="home"):
                    with Horizontal(id="home-grid"):
                        for mode, title in zip(HOME_QUERIES, ("Priorités", "Remises à zéro", "Journal")):
                            with Vertical(classes="home-card"):
                                yield Button(title, id=f"home-{mode}")
                                yield Static("", id=f"peek-{mode}", markup=False)
                    with Horizontal(id="home-links", classes="bar"):
                        yield Button("Zone ici", id="home-zone")
                        yield Button("Événements", id="home-events")
                        yield Button("Alertes", id="home-alerts")
                yield OptionList(id="library")
                with Vertical(id="result"):
                    yield Static("", id="summary", markup=False)
                    with Horizontal(id="result-controls"):
                        yield Select([], id="section", prompt="Résultat")
                        yield Input(placeholder="Filtrer les lignes · Ctrl+F", id="filter")
                    yield LoadingIndicator(id="loading")
                    yield ResultTable(id="rows", zebra_stripes=True, cursor_type="cell")
                    with VerticalScroll(id="result-text"):
                        yield Static("", id="result-body")
                        yield Markdown("", id="result-markdown")
                    with VerticalScroll(id="details"):
                        yield Static("", id="details-title", markup=False)
                        yield Static("", id="details-body")
                        yield Horizontal(id="details-actions")
                    with Horizontal(id="actions", classes="bar"):
                        yield Button("Détails", id="row-details", tooltip="F2")
                        yield Button("Options", id="options")
                        yield Button("Texte", id="raw")
                        yield Button("Relire", id="refresh", tooltip="Actualiser · F5")
        yield Prompt(completions())
        yield Footer()

    def find(self, name, cls=Static):
        return self.query_one(f"#{name}", cls)

    def on_mount(self):
        nav = self.find("nav", Tree)
        nav.show_root = False
        root = nav.root
        root.expand()
        root.add_leaf("Accueil", ("page", "home"))
        for category in GROUPS:
            section = root.add(category)
            submenus = {}
            for view in VIEWS:
                if view.category != category:
                    continue
                if view.submenu not in submenus:
                    submenus[view.submenu] = section.add(view.submenu)
                submenus[view.submenu].add_leaf(view.label, ("command", view.key))
            if category == "Suivi":
                section.add_leaf("Favoris de commandes", ("page", "favorites"))
                section.add_leaf("Historique du terminal", ("page", "history"))
            if category == "Paramètres":
                section.add_leaf("Réglages du terminal", ("page", "settings"))
                section.add_leaf("Aide et commandes", ("page", "help"))
        self.apply_size(self.size.width, self.size.height)
        self.update_connection()
        self.show_page()
        self.action_prompt()
        self.set_interval(4, self.update_connection)
        self.set_interval(2, self.poll_cache)

    def on_resize(self, event):
        if self.is_mounted:
            self.apply_size(event.size.width, event.size.height)

    def apply_size(self, width, height):
        self.narrow = width < 76
        self.short = height < 13
        self.screen.set_class(self.short, "short")
        self.screen.set_class(self.narrow, "narrow")
        self.screen.set_class(width < 50, "tiny")
        self.update_side()
        self.show_status()

    def update_side(self):
        self.find("side", Vertical).display = self.narrow_open if self.narrow else self.side_open
        self.find("desk", Vertical).display = not (self.narrow and self.narrow_open)

    def action_menu(self):
        if self.narrow:
            self.narrow_open = not self.narrow_open
        else:
            self.side_open = not self.side_open
        self.update_side()
        if self.find("side", Vertical).display:
            self.find("nav", Tree).focus()
        else:
            self.action_prompt()

    def close_small_menu(self):
        if self.narrow_open:
            self.narrow_open = False
            self.update_side()

    def action_prompt(self):
        self.find("prompt", Prompt).focus()

    @on(Tree.NodeSelected, "#nav")
    def nav_selected(self, event):
        if not event.node.data:
            return
        kind, value = event.node.data
        self.close_small_menu()
        if kind == "command":
            self.open_view(VIEW_BY_KEY[value])
        else:
            self.open_library(value)

    def update_connection(self):
        try:
            bridge = paths.find_bridge()
            ready = (bridge / "ready").stat()
            link = (str(bridge), ready.st_mtime_ns)
        except (OSError, ValueError, TypeError):
            link = None
        if link != self.link:
            self.link = link
            if link:
                self.link_identity = diagnostic.identity(bridge) or {}
                self.stale_dll = bool(diagnostic.stale_warning(bridge))
                self.profile = None
                self.character = None
                self.profile_checked = 0.0
                self.cache.clear()
                self.home_data.clear()
                self.home_stamp = None
            if self.page.kind == "result":
                self.show_notice()
        self.show_status()
        if self.link and not self.profile_loading and time.monotonic() - self.profile_checked >= 45:
            self.profile_loading = True
            self.refresh_profile(self.link)
        if self.page.kind == "home":
            self.show_home()

    @work(group="profile")
    async def refresh_profile(self, link):
        try:
            reply = await tui.ask_guide(["perso"], private_profile=True)
            if link != self.link:
                return
            self.profile_checked = time.monotonic()
            previous = self.character
            self.profile = reply
            info = reply.data if reply.ok and isinstance(reply.data, dict) else {}
            self.character = str(info.get("personnage") or "") or None
            if previous and previous != self.character:
                self.cache.clear()
                self.home_data.clear()
                self.home_stamp = None
            self.show_status()
            if self.page.kind == "home":
                self.show_home()
                if reply.ok:
                    self.refresh_home_if_needed()
        finally:
            self.profile_loading = False

    def show_status(self):
        version = self.link_identity.get("version") if self.link else None
        plugin = f"Dalamud {version}" if version else "Dalamud"
        profile = self.profile
        info = profile.data if profile and isinstance(profile.data, dict) else {}
        name = str(info.get("personnage") or "")
        job_zone = ""
        if profile and profile.ok and profile.lines:
            job_zone = profile.lines[0].removeprefix("Job actuel : ").rstrip(".").replace(" · zone : ", " · ")
        game = self.link_identity.get("game") if self.link else None
        tagline = f"{plugin} · ff14 {__version__} · IA {'active' if self.use_claude else 'coupée'}"
        if self.stale_dll and self.link:
            tagline += " · DLL à recharger"
        if game and not self.narrow and not self.short:
            tagline += f" · Jeu {game}"
        if not self.link:
            color, primary = "#ff9b9b", "● Hors ligne"
        elif profile is None:
            color, primary = "#efcd88", "● Vérification de la connexion"
        elif not profile.ok:
            color, primary = "#efcd88", "● Personnage indisponible"
        else:
            color, primary = "#a9e5bd", "● Connecté"
        line = Text(primary, style=color, no_wrap=True, overflow="ellipsis")
        if self.link and profile and profile.ok:
            if name:
                line.append(" · " + name)
            if job_zone:
                line.append(("\n" if self.narrow and not self.short else " · ") + job_zone)
        elif self.narrow and not self.short:
            line.append("\n")
        line.append("\n" + tagline)
        self.find("status").update(line)

    def open_library(self, kind):
        self.open_page(Page(kind, TITLE_FOR[kind]))
        if kind != "home":
            self.find("library", OptionList).focus()

    def open_page(self, page):
        self.close_small_menu()
        if page is not self.page:
            self.stack.append(self.page)
            self.page = page
        self.detail = None
        self.raw = False
        self.show_page()

    def action_back(self):
        if self.detail is not None or self.raw:
            self.detail = None
            self.raw = False
            self.show_result()
        elif self.stack:
            self.page = self.stack.pop()
            self.show_page()
        elif self.page.kind != "home":
            self.open_library("home")

    def show_page(self):
        page = self.page
        view = view_for(page.argv)
        trail = f"{view.category} › {view.submenu}" if view else {
            "home": "Accueil", "history": "Suivi", "favorites": "Suivi", "help": "Paramètres", "settings": "Paramètres",
        }.get(page.kind, "Réponse de Claude" if page.claude else "Commande")
        self.find("path").update(trail)
        self.find("title").update(page.title)
        self.find("back", Button).display = bool(self.stack)
        self.find("pin", Button).display = bool(page.argv and page.argv[0] in COMMANDS)
        self.find("pin", Button).label = "★" if page.argv in self.favorites else "☆"
        self.find("home", VerticalScroll).display = page.kind == "home"
        self.find("library", OptionList).display = page.kind not in {"home", "result"}
        self.find("result", Vertical).display = page.kind == "result"
        self.show_notice()
        if page.kind == "home":
            self.show_home()
            self.refresh_home_if_needed()
        elif page.kind == "result":
            self.show_result()
        else:
            self.show_library()

    def show_notice(self):
        page = self.page
        notice = self.find("notice")
        notice.set_class(False, "error")
        notice.set_class(False, "busy")
        if page.kind == "home":
            if not self.link:
                result = ("Dalamud hors ligne · dernier relevé à " + time.strftime("%H:%M:%S", time.localtime(self.home_stamp))
                          if self.home_stamp else "Dalamud hors ligne. Lance FFXIV et active Guide FFXIV Terminal.")
            elif self.home_loading or self.profile is None:
                result = "Lecture du personnage et des échéances…"
            elif not self.profile.ok:
                result = self.profile.lines[0] if self.profile.lines else "Connecte ton personnage en jeu."
            elif self.home_stamp:
                result = "Mis à jour à " + time.strftime("%H:%M:%S", time.localtime(self.home_stamp)) + " · F5 actualise"
            else:
                result = ""
        elif page.kind == "result":
            cmd = command_text(page.argv) if page.argv else page.text
            if page.loading:
                result = "Chargement · " + cmd
                notice.add_class("busy")
            elif page.cached_at:
                age = max(0, int(time.time() - page.cached_at))
                result = f"Copie de session · il y a {age}s · {cmd}"
            elif page.live_source and page.live_source != self.link:
                result = "Dernier résultat · connexion changée · " + cmd
            elif page.replies:
                errors = sum(not reply.ok for reply in page.replies)
                status = "Erreur" if errors == len(page.replies) else "Résultat partiel" if errors else "Claude" if page.claude else "Guide"
                notice.set_class(bool(errors), "error")
                result = f"{status} · {sum(reply.seconds for reply in page.replies):.1f} s · {cmd}"
            else:
                result = cmd
        else:
            result = {
                "help": "Ctrl+P palette · F6 commande · ←→ / Entrée dans les tableaux · F2 détails · F5 actualiser",
                "history": "Session en cours · Entrée ouvre une réponse · Ctrl+L efface",
                "favorites": "Ctrl+D ou ☆ sur une commande pour la garder ici",
                "settings": "Réglages, diagnostic et maintenance",
            }[page.kind]
        notice.update(result)
        notice.display = bool(result)

    def show_home(self):
        self.show_notice()
        for mode in HOME_QUERIES:
            reply = self.home_data.get(mode)
            if reply and reply.ok:
                if mode == "journal":
                    state = self.profile.data if self.profile and isinstance(self.profile.data, dict) else {}
                    progression = (f"{state['quetesTerminees']} terminées · {state['quetesEnCours']} en cours"
                                   if "quetesTerminees" in state and "quetesEnCours" in state else
                                   next((line.removeprefix("Quêtes terminées lues : ") for line in
                                         (self.profile.lines if self.profile else []) if line.startswith("Quêtes terminées lues")), ""))
                    entries = [row.cells[0] for section in document(reply).sections for row in section.rows][:2]
                    lines = [progression, *map(str, entries)] if entries else [progression, reply.lines[0] if reply.lines else "Journal vide"]
                elif isinstance(reply.data, list):
                    records = [row for row in reply.data if isinstance(row, dict)][:3]
                    lines = [f"{row.get('nom', '—')} · {row.get('etat') or row.get('local') or '—'}" for row in records]
                    lines = lines or ["Aucune entrée signalée"]
                else:
                    lines = reply.lines[:3]
            elif reply and reply.lines:
                lines = reply.lines[:2]
            else:
                lines = ["En attente du personnage" if self.link else "Données indisponibles hors ligne"]
            self.find(f"peek-{mode}").update("\n".join(filter(None, lines)))

    def refresh_home_if_needed(self, force=False):
        stale = not self.home_stamp or time.time() - self.home_stamp > 180
        if (force or stale) and self.link and self.profile and self.profile.ok and not self.home_reading:
            self.home_reading = True
            self.home_loading = True
            self.show_notice()
            self.load_home(self.link)

    @work(group="home")
    async def load_home(self, link):
        try:
            for mode in HOME_QUERIES:
                if self.page.kind != "home" or link != self.link:
                    return
                reply = await tui.ask_guide([mode])
                if link != self.link:
                    return
                self.home_data[mode] = reply
                self.remember_result(reply, link)
                if self.page.kind == "home":
                    self.show_home()
            self.home_stamp = time.time()
        finally:
            self.home_loading = False
            self.home_reading = False
            if self.page.kind == "home":
                self.show_home()

    def show_library(self):
        widget = self.find("library", OptionList)
        widget.clear_options()
        self.library_actions = {}
        items = []
        if self.page.kind == "help":
            for category in GROUPS:
                items.append((category, None))
                items.extend((f"{view.label} · {view.key}  /  {view.command.help}", partial(self.open_view, view))
                             for view in VIEWS if view.category == category)
        elif self.page.kind == "favorites":
            self.favorites = read_favorites()
            items = [(command_text(argv), partial(self.submit_exact, argv)) for argv in self.favorites]
            if not items:
                items = [("Aucun favori enregistré", None)]
        elif self.page.kind == "history":
            items = [(("Claude · " if page.claude else "Guide · ") + (page.text or page.title), partial(self.open_page, page))
                     for page in reversed(self.history)]
            if not items:
                items = [("Aucune réponse enregistrée pendant cette session", None)]
        else:
            items = [
                (f"Claude · {'activé' if self.use_claude else 'désactivé'} · basculer", self.toggle_claude),
                ("Vérifier le plugin et les sources", partial(self.submit_exact, ("diagnostic",))),
                ("Voir les versions", partial(self.submit_exact, ("version",))),
                ("État du cache statique", partial(self.submit_exact, ("cache", "statut"))),
                ("Ouvrir l’aide des commandes", self.action_help),
            ]
        options = []
        for index, (label, action) in enumerate(items):
            key = str(index)
            self.library_actions[key] = action
            options.append(Option(Text(label), id=key, disabled=action is None))
        widget.add_options(options)
        if options:
            widget.highlighted = next((i for i, opt in enumerate(options) if not opt.disabled), None)

    @on(OptionList.OptionSelected, "#library")
    def choose_library(self, event):
        if action := self.library_actions.get(event.option.id):
            action()

    def open_view(self, view):
        self.close_small_menu()
        if view.form:
            self.edit_form(view)
        else:
            self.submit_exact(view.argv)

    def edit_form(self, view, previous=()):
        self.push_screen(CommandForm(view, previous), lambda args: self.submit_exact(args) if args else None)

    def submit_exact(self, argv, *, confirm=True):
        argv = tuple(argv)
        if confirm and sensitive(argv):
            self.push_screen(ConfirmCommand(argv, command_text(argv)),
                             lambda accepted: self.submit_exact(argv, confirm=False) if accepted else None)
            return
        self.start_request(command_text(argv), argv)

    def toggle_claude(self):
        self.use_claude = not self.use_claude
        self.show_status()
        if self.page.kind == "settings":
            self.show_library()
        self.notify("Claude activé." if self.use_claude else "Claude désactivé.")

    def handle_input(self, text):
        key = normalize(text)
        if key in {"/aide", "/help", "aide", "help", "?"}:
            self.action_help()
        elif key == "/accueil":
            self.open_library("home")
        elif key == "/favoris":
            self.open_library("favorites")
        elif key == "/historique":
            self.action_history()
        elif key in {"/clear", "clear", "/effacer"}:
            self.action_clear_history()
        elif key in {"/quit", "/exit", "exit", "quit"}:
            self.exit()
        elif key in {"/ia off", "/ia on"}:
            if self.use_claude != key.endswith("on"):
                self.toggle_claude()
        else:
            words = tui.split_words(text)
            if words and normalize(words[0]) in COMMANDS:
                plan = tui.plan_for(text)
                self.submit_exact(plan.attempts[0], confirm=False)
            else:
                self.start_request(text)

    @on(Input.Submitted, "#prompt")
    def prompt_sent(self, event):
        text = event.value.strip()
        if text:
            event.input.remember(text)
            event.input.value = ""
            self.handle_input(text)

    def start_request(self, text, argv=()):
        view = view_for(argv)
        page = Page("result", view.label if view else text, text, argv, loading=True)
        self.open_page(page)
        if argv and argv in self.cache and not self.link:
            reply, stamp = self.cache[argv]
            page.replies = [reply]
            page.loading = False
            page.cached_at = stamp
            self.history.append(page)
            self.show_page()
        else:
            self.run_request(page, self.link, self.use_claude, self.history_epoch)

    def remember_result(self, reply, link):
        argv = reply.argv
        if reply.ok and link and link == self.link and argv and COMMANDS[argv[0]].kind != "local" and not sensitive(argv):
            self.cache[argv] = (reply, time.time())
            self.cache.move_to_end(argv)
            if len(self.cache) > MAX_CACHE:
                self.cache.popitem(last=False)

    @work(group="requests")
    async def run_request(self, page, link, use_claude, history_epoch):
        async with self.request_lock:
            await self.execute_request(page, link, use_claude, history_epoch)

    async def execute_request(self, page, link, use_claude, history_epoch):
        try:
            if page.argv:
                replies = [await tui.ask_guide(list(page.argv))]
            else:
                plan, replies, page.claude = await tui.answer(page.text, use_claude)
                page.title = "Claude" if page.claude else plan.label
                if not page.claude and len(replies) == 1:
                    page.argv = replies[0].argv
            page.replies = replies
            page.live_source = link if not page.claude and any(
                reply.argv and COMMANDS[reply.argv[0]].kind != "local" for reply in replies) else None
            for reply in replies:
                self.remember_result(reply, link)
            if page.argv and replies and not replies[0].ok and not self.link and page.argv in self.cache:
                reply, page.cached_at = self.cache[page.argv]
                page.replies = [reply]
        except OSError as error:
            page.replies = [tui.Reply(False, [str(error)], 0)]
        finally:
            page.loading = False
        if history_epoch == self.history_epoch:
            self.history.append(page)
        if self.page is page:
            self.show_page()

    def poll_cache(self):
        page = self.page
        if self.cache_checking or not self.link or page.loading or not page.argv or page.argv[0] != "cache" or not page.replies:
            return
        data = page.replies[0].data
        job = data.get("job") if isinstance(data, dict) else None
        if isinstance(job, dict) and job.get("enCours") is True:
            self.cache_checking = True
            self.watch_cache(page, self.link)

    @work(group="cache-status")
    async def watch_cache(self, page, link):
        try:
            reply = await tui.ask_guide(["cache", "statut"])
            if reply.ok and link == self.link:
                page.replies = [reply]
                if page is self.page and self.detail is None and not self.raw:
                    self.show_result()
        finally:
            self.cache_checking = False

    def action_help(self):
        self.open_library("help")

    def action_history(self):
        self.open_library("history")

    def action_clear_history(self):
        self.history.clear()
        self.history_epoch += 1
        prompt = self.find("prompt", Prompt)
        prompt.history.clear()
        prompt.position = 0
        prompt.draft = ""
        if self.page.kind == "history":
            self.show_library()
        self.notify("Historique effacé.")

    def action_favorite(self):
        page = self.page
        if not page.argv or page.argv[0] not in COMMANDS:
            self.notify("Ouvre une commande pour l’ajouter à tes favoris.")
            return
        picks = read_favorites()
        removed = page.argv in picks
        if removed:
            picks.remove(page.argv)
        else:
            picks.insert(0, page.argv)
        try:
            write_favorites(picks[:100])
        except OSError:
            self.notify("Impossible d’enregistrer les favoris.", severity="error")
            return
        self.favorites = picks[:100]
        self.find("pin", Button).label = "☆" if removed else "★"
        self.notify("Favori retiré." if removed else "Favori enregistré.")

    def action_refresh_page(self):
        page = self.page
        if page.kind == "home":
            self.profile_checked = 0.0
            self.update_connection()
            self.refresh_home_if_needed(force=True)
        elif page.kind == "result" and not page.loading:
            if page.argv:
                self.submit_exact(("cache", "statut") if page.argv[0] == "cache" else page.argv)
            else:
                self.start_request(page.text)
        elif page.kind == "favorites":
            self.show_library()

    @on(Button.Pressed)
    def action_button(self, event):
        key = event.button.id
        if key in HOME_LINKS:
            self.submit_exact(tuple(HOME_LINKS[key].split()))
        elif key == "menu-button":
            self.action_menu()
        elif key == "back":
            self.action_back()
        elif key == "pin":
            self.action_favorite()
        elif key == "refresh":
            self.action_refresh_page()
        elif key == "row-details":
            self.action_details()
        elif key == "options":
            view = view_for(self.page.argv)
            if view:
                base = view if view.argv[0] == "carte" or view.argv in {("suivi", "ajoute"), ("suivi", "retire")} else VIEW_BY_KEY[view.argv[0]]
                self.edit_form(replace(base, form=True), self.page.argv[len(base.argv):])
        elif key == "raw":
            self.raw = not self.raw
            self.detail = None
            self.show_result()
        elif event.button.name == "open-detail" and self.detail and self.detail.open:
            self.submit_exact(self.detail.open)
        elif event.button.name == "marker" and self.detail and self.detail.marker:
            self.submit_exact(self.detail.marker)

    def show_result(self):
        page = self.page
        replies = page.replies
        self.documents = [document(reply) for reply in replies] if not page.claude else []
        self.picker_sections = {
            f"{index}:{subindex}": (index, section)
            for index, doc in enumerate(self.documents) for subindex, section in enumerate(doc.sections)
        }
        for index, doc in enumerate(self.documents):
            if not doc.sections:
                self.picker_sections[f"{index}:-1"] = (index, None)
        self.picker_sections = dict(sorted(self.picker_sections.items(), key=lambda item: item[1][0]))
        current = page.section if page.section in self.picker_sections else next(iter(self.picker_sections), "")
        page.section = current
        selected = self.picker_sections.get(current)
        page.result_index = selected[0] if selected else 0

        chooser = self.find("section", Select)
        sections = [(Text(
            (replies[i].command + " · " if len(replies) > 1 and replies[i].command else "") +
            (section.title if section is not None else "Réponse")
        ), key) for key, (i, section) in self.picker_sections.items()]
        if sections:
            chooser.set_options(sections)
            chooser.value = current
        else:
            chooser.clear()
        self.paint_result()

    def paint_result(self):
        page = self.page
        item = self.picker_sections.get(page.section)
        table_visible = bool(item and item[1] is not None and not (page.loading or page.claude or self.raw or self.detail))
        self.visible_rows = table_visible
        summary = self.find("summary")
        summary.display = bool(item and table_visible)
        if summary.display:
            summary.update(self.documents[page.result_index].summary)
        self.find("section", Select).display = len(self.picker_sections) > 1 and not (self.detail or self.raw)
        filter_box = self.find("filter", Input)
        filter_box.display = table_visible
        chooser_visible = self.find("section", Select).display
        controls = self.find("result-controls", Horizontal)
        controls.display = table_visible or chooser_visible
        controls.set_class(table_visible and not chooser_visible, "filter-only")
        if filter_box.value != page.filter_text:
            filter_box.value = page.filter_text
        self.find("loading", LoadingIndicator).display = page.loading
        table = self.find("rows", ResultTable)
        table.display = table_visible
        raw_area = self.find("result-text", VerticalScroll)
        raw_area.display = not (page.loading or table_visible or self.detail)
        details = self.find("details", VerticalScroll)
        details.display = bool(self.detail)
        self.find("actions", Horizontal).display = not page.loading
        self.find("row-details", Button).display = table_visible or bool(self.detail)
        self.find("row-details", Button).label = "Fermer" if self.detail else "Détails"
        view = view_for(page.argv)
        self.find("options", Button).display = bool(view and (view.field or view.command.options or
                                                              view.command.query and view.argv[0] not in {"cache", "carte"}))
        self.find("raw", Button).display = bool(item and item[1] is not None and self.detail is None and not page.loading)
        self.find("raw", Button).label = "Tableau" if self.raw else "Texte"
        if table_visible:
            self.fill_rows(item[1])
        if raw_area.display:
            self.fill_response(raw_area)
        if details.display:
            self.fill_details(details)

    def fill_rows(self, section):
        table = self.find("rows", ResultTable)
        position = table.cursor_coordinate
        table.clear(columns=True)
        rows = list(section.rows)
        words = normalize(self.page.filter_text).split()
        if words:
            rows = [row for row in rows if all(word in normalize(" ".join(map(display_cell, row.cells))) for word in words)]
        column = self.page.sort_column
        labels = list(section.columns)
        if column is not None and column < len(labels):
            rows.sort(key=lambda row: sort_key(row.cells[column]), reverse=self.page.reverse)
            labels[column] += " ↓" if self.page.reverse else " ↑"
        max_width = max(10, min(36, (self.size.width - (30 if self.side_open and not self.narrow else 0)) // 2))
        for index, label in enumerate(labels):
            longest = max((Text(display_cell(row.cells[index])).cell_len for row in rows), default=0)
            table.add_column(Text(label), width=min(max_width, max(Text(label).cell_len, longest)))
        self.table_rows = rows
        for row in rows:
            cells = []
            for index, value in enumerate(row.cells):
                text = display_cell(value)
                clickable = (index == 0 and row.open) or (row.marker and COORDINATES.search(text))
                cells.append(Text(text, style="underline #99e9e2" if clickable else "", overflow="ellipsis", no_wrap=True))
            table.add_row(*cells)
        if not rows:
            table.add_row(Text("Aucune ligne" if not words else "Aucune correspondance"), *(Text("") for _ in labels[1:]))
        else:
            table.move_cursor(row=min(position.row, len(rows) - 1), column=min(position.column, len(labels) - 1))

    def fill_response(self, area):
        """Updates the persistent response widgets in place (no unmount/remount, no duplicate ids)."""
        page = self.page
        body = self.find("result-body")
        markdown = self.find("result-markdown", Markdown)
        reply = page.replies[page.result_index] if page.replies else None
        as_markdown = bool(reply and page.claude and reply.ok)
        body.display = not as_markdown
        markdown.display = as_markdown
        if reply is None:
            body.update(Text("Réponse vide."))
        elif as_markdown:
            markdown.update("\n".join(reply.lines) or "Réponse vide.")
        else:
            body.update(tui.render(reply.lines or ["Aucune donnée renvoyée."]))
        area.scroll_home(animate=False)

    def fill_details(self, area):
        """Updates the detail drawer in place; only the action buttons are rebuilt, serially."""
        row = self.detail
        cells = list(row.cells)
        self.find("details-title").update(Text(display_cell(cells[0])))
        contents = list(row.details) or [display_cell(value) for value in cells[1:] if value is not None]
        self.find("details-body").update(tui.render(contents or ["Aucun détail supplémentaire."]))
        coordinates = list(dict.fromkeys(match.group(0) for line in [*map(display_cell, cells), *contents]
                                         for match in COORDINATES.finditer(line)))
        actions = []
        if row.open:
            actions.append(Button(COMMANDS[row.open[0]].label, name="open-detail", classes="coord"))
        if row.marker:
            actions.extend(Button(coords + (" · Carte" if coordinates else ""), name="marker", classes="coord")
                           for coords in (coordinates or ["Marqueur en jeu"]))
        self.detail_generation += 1
        self.replace_detail_actions(self.detail_generation, actions)
        area.scroll_home(animate=False)

    @work(group="detail-actions", exclusive=True)
    async def replace_detail_actions(self, generation, actions):
        """Swaps the action buttons once the previous ones are really gone (Textual removal is asynchronous)."""
        bar = self.find("details-actions", Horizontal)
        await bar.remove_children()
        if generation != self.detail_generation or not self.is_mounted:
            return
        if actions:
            await bar.mount_all(actions)
            if self.detail is not None:
                self.focus_detail_action()

    def focus_detail_action(self):
        area = self.find("details", VerticalScroll)
        if area.display:
            buttons = area.query(Button)
            if buttons:
                buttons.first().focus()

    def activate_cell(self, row, column, *, link_only=False):
        if not self.visible_rows or row < 0 or row >= len(self.table_rows):
            return False
        item = self.table_rows[row]
        if column < len(item.cells) and item.marker and COORDINATES.search(display_cell(item.cells[column])):
            self.submit_exact(item.marker)
        elif column == 0 and item.open:
            self.submit_exact(item.open)
        elif not link_only:
            self.detail = item
            self.paint_result()
        else:
            return False
        return True

    @on(DataTable.CellSelected, "#rows")
    def cell_picked(self, event):
        self.activate_cell(event.coordinate.row, event.coordinate.column)

    @on(DataTable.HeaderSelected, "#rows")
    def column_picked(self, event):
        self.set_sort(event.column_index)
        self.find("rows", ResultTable).focus()

    def set_sort(self, column):
        if self.page.sort_column == column:
            self.page.reverse = not self.page.reverse
        else:
            self.page.sort_column = column
            self.page.reverse = False
        self.paint_result()

    def action_sort(self):
        if self.visible_rows:
            self.set_sort(self.find("rows", ResultTable).cursor_coordinate.column)

    def action_filter(self):
        if self.visible_rows:
            self.find("filter", Input).focus()

    @on(Input.Changed, "#filter")
    def filter_changed(self, event):
        if self.visible_rows and event.value == event.input.value and event.value != self.page.filter_text:
            self.page.filter_text = event.value
            self.paint_result()

    @on(Select.Changed, "#section")
    def section_changed(self, event):
        if (self.page.kind == "result" and event.value in self.picker_sections and event.value == event.select.value
                and event.value != self.page.section):
            self.page.section = event.value
            self.page.result_index = self.picker_sections[event.value][0]
            self.page.sort_column = None
            self.paint_result()

    def action_details(self):
        table = self.find("rows", ResultTable)
        row = table.selected_index()
        if self.detail:
            self.detail = None
            self.paint_result()
            table.focus()
        elif self.visible_rows and 0 <= row < len(self.table_rows):
            self.detail = self.table_rows[row]
            self.paint_result()


command_text = tui.command_text
