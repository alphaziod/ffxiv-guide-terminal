"""Textual widgets shared by cockpit views."""

from __future__ import annotations

from functools import partial

from rich.text import Text
from textual import events, on
from textual.binding import Binding
from textual.command import DiscoveryHit, Hit, Provider
from textual.containers import Horizontal, Vertical, VerticalScroll
from textual.coordinate import Coordinate
from textual.screen import ModalScreen
from textual.suggester import SuggestFromList
from textual.widgets import Button, Checkbox, DataTable, Input, Label, Select, Static

try:
    from .commands import UI_COMMANDS, VIEWS, normalize, sensitive
except ImportError:  # run as a plain script
    from commands import UI_COMMANDS, VIEWS, normalize, sensitive


class Prompt(Input):
    """The command input keeps a separate, navigable line history."""

    BINDINGS = [Binding("up", "older", show=False), Binding("down", "newer", show=False)]

    def __init__(self, suggestions):
        super().__init__(id="prompt", placeholder="Commande ou question · → complète",
                         suggester=SuggestFromList(suggestions, case_sensitive=False))
        self.history: list[str] = []
        self.position = 0
        self.draft = ""

    def remember(self, text: str) -> None:
        if not self.history or self.history[-1] != text:
            self.history = [*self.history[-99:], text]
        self.position = len(self.history)
        self.draft = ""

    def action_older(self) -> None:
        if self.position == len(self.history):
            self.draft = self.value
        if self.position > 0:
            self.position -= 1
            self.value = self.history[self.position]
            self.cursor_position = len(self.value)

    def action_newer(self) -> None:
        if self.position < len(self.history):
            self.position += 1
            self.value = self.history[self.position] if self.position < len(self.history) else self.draft
            self.cursor_position = len(self.value)


class GuidePalette(Provider):
    def entries(self):
        for command, label in UI_COMMANDS[:4]:
            yield command, label, "", partial(self.app.handle_input, command)
        for view in VIEWS:
            yield view.key, view.label, view.command.help, partial(self.app.open_view, view)
        for command, label in UI_COMMANDS[4:]:
            yield command, label, "", partial(self.app.handle_input, command)

    async def discover(self):
        for cmd, label, help_text, callback in self.entries():
            yield DiscoveryHit(Text(f"{label}  ·  {cmd}"), callback, help=help_text or None)

    async def search(self, query):
        query = normalize(query).strip()
        matcher = self.matcher(query)
        words = query.split()
        for cmd, label, help_text, callback in self.entries():
            visible = f"{label}  ·  {cmd}"
            normalized_cmd = normalize(cmd)
            normalized_label = normalize(label)
            if query in (normalized_cmd, normalized_label):
                score = 5
            elif normalized_cmd.startswith(query) or normalized_label.startswith(query):
                score = 4
            elif all(term in normalize(visible) for term in words):
                score = 3
            elif all(term in normalize(help_text) for term in words):
                score = 2
            else:
                fuzzy = matcher.match(normalize(visible))
                score = fuzzy / (1 + fuzzy)
            if score:
                yield Hit(score, Text(visible), callback, text=visible, help=help_text or None)


class CommandForm(ModalScreen):
    BINDINGS = [Binding("escape", "cancel", show=False)]
    DEFAULT_CSS = """
    CommandForm, ConfirmCommand { align: center middle; background: #080c11 75%; }
    .dialog { width: 68; max-width: 96%; max-height: 90%; height: auto;
              background: #16212c; border: round #55778a; padding: 0 1; }
    .dialog-title { height: 1; color: #9be3de; text-style: bold; }
    .dialog-copy { height: auto; color: #b9c8d2; margin-bottom: 1; }
    .dialog-fields { height: auto; max-height: 16; }
    .dialog-fields Label { height: auto; color: #aebdca; }
    .dialog-fields Input { margin-bottom: 0; }
    .dialog-fields Checkbox { height: 1; border: none; padding: 0; }
    .dialog-error { height: auto; color: #ff9b9b; }
    .dialog-buttons { height: 1; margin-top: 1; }
    .dialog-buttons Button { min-width: 0; height: 1; border: none; padding: 0 1; margin-right: 1; }
    """

    def __init__(self, view, previous=()):
        super().__init__()
        self.view = view
        self.query_text, self.values = self.read_arguments(previous)

    def read_arguments(self, previous):
        declared = {name: option for option in self.view.command.options
                    for name in (option.flag, option.alias) if name}
        words, values = [], {}
        remaining = iter(previous)
        for word in remaining:
            name, equal, value = word.partition("=")
            option = declared.get(name)
            if option is None:
                words.append(word)
            elif option.group:
                values[option.group] = option.flag
            elif option.value:
                values[option.key] = value if equal else next(remaining, "")
            else:
                values[option.key] = True
        return " ".join(words), values

    def compose(self):
        view = self.view
        with Vertical(classes="dialog"):
            yield Static(Text(f"{view.category} › {view.label}"), classes="dialog-title")
            yield Static(Text(view.command.help), classes="dialog-copy")
            with VerticalScroll(classes="dialog-fields"):
                if view.field:
                    yield Label(Text(view.field + (" (requis)" if view.required else "")))
                    yield Input(value=self.query_text, id="argument", max_length=250, placeholder=view.field)
                groups = {}
                for option in view.command.options:
                    if option.flag in view.argv:
                        continue
                    if option.group:
                        groups.setdefault(option.group, []).append(option)
                        continue
                    id_ = f"option-{option.key}"
                    if option.value:
                        yield Label(Text(option.label))
                        if option.choices:
                            yield Select([(choice, choice) for choice in option.choices], id=id_, prompt="Par défaut")
                        else:
                            yield Input(value=self.values.get(option.key, ""), id=id_, placeholder=str(option.default) if option.default is not None else option.value,
                                        type="integer" if option.value == "GILS" else "text", max_length=250)
                    else:
                        yield Checkbox(Text(option.label), value=bool(self.values.get(option.key)), id=id_)
                for key, options in groups.items():
                    if any(opt.flag in view.argv for opt in options):
                        continue
                    yield Label("Type de quêtes" if key == "couleur" else "Note manuelle")
                    yield Select([(opt.label, opt.flag) for opt in options], id=f"group-{key}", prompt="Par défaut")
            yield Static("", classes="dialog-error", id="form-error", markup=False)
            with Horizontal(classes="dialog-buttons"):
                yield Button("Exécuter", variant="primary", id="run-form")
                yield Button("Fermer", id="cancel-form")

    def on_mount(self):
        for option in self.view.command.options:
            key = option.group or option.key
            if key in self.values:
                widget_id = f"group-{key}" if option.group else f"option-{key}"
                pickers = self.query(f"#{widget_id}").filter(Select)
                if pickers and (not option.choices or self.values[key] in option.choices):
                    pickers.first().value = self.values[key]
        fields = self.query("Input, Select, Checkbox")
        (fields.first() if fields else self.query_one("#run-form")).focus()

    def action_cancel(self):
        self.dismiss(None)

    @on(Button.Pressed, "#cancel-form")
    def cancel_form(self):
        self.action_cancel()

    @on(Input.Submitted)
    @on(Button.Pressed, "#run-form")
    def submit(self):
        options = []
        for option in self.view.command.options:
            if option.group:
                widget = self.query(f"#group-{option.group}").first() if self.query(f"#group-{option.group}") else None
                if widget is not None and widget.value == option.flag:
                    options.append(option.flag)
                continue
            widgets = self.query(f"#option-{option.key}")
            if not widgets:
                continue
            widget = widgets.first()
            if isinstance(widget, Checkbox) and widget.value:
                options.append(option.flag)
            elif isinstance(widget, Input) and widget.value.strip():
                options.extend((option.flag, widget.value.strip()))
            elif isinstance(widget, Select) and not widget.is_blank():
                options.extend((option.flag, widget.value))
        argument = self.query("#argument")
        try:
            argv = self.view.build(argument.first().value if argument else "", tuple(options))
        except ValueError as error:
            self.query_one("#form-error", Static).update(str(error))
            return
        self.dismiss(tuple(argv))


class ConfirmCommand(ModalScreen):
    BINDINGS = [Binding("escape", "cancel", show=False)]

    def __init__(self, argv, text, warning=None):
        super().__init__()
        self.argv = argv
        self.text = text
        self.warning = warning if warning is not None else sensitive(argv)

    def compose(self):
        with Vertical(classes="dialog"):
            yield Static("Confirmer l’action", classes="dialog-title")
            yield Static(Text(self.text + "\n" + self.warning), classes="dialog-copy")
            with Horizontal(classes="dialog-buttons"):
                yield Button("Annuler", id="cancel-command")
                yield Button("Confirmer", variant="warning", id="confirm-command")

    def action_cancel(self):
        self.dismiss(False)

    @on(Button.Pressed, "#cancel-command")
    def cancel(self):
        self.action_cancel()

    @on(Button.Pressed, "#confirm-command")
    def confirm(self):
        self.dismiss(True)


class ResultTable(DataTable):
    """A click on a link cell activates it. Other cells keep native table behavior."""

    def on_click(self, event: events.Click) -> None:
        row = event.style.meta.get("row", -1)
        column = event.style.meta.get("column", -1)
        if row >= 0 and column >= 0 and not event.style.meta.get("out_of_bounds"):
            if self.app.activate_cell(row, column, link_only=True):
                if self.is_attached:
                    self.move_cursor(row=row, column=column)
                event.prevent_default()
                event.stop()

    def selected_index(self) -> int:
        return self.cursor_coordinate.row

    def select_first(self) -> None:
        self.cursor_coordinate = Coordinate(0, 0)
