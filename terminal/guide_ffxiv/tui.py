#!/usr/bin/env python3
"""ff14 — a small terminal app for the Guide FFXIV plugin.

Type a guide command ("chasse", "quete Hawthorne", "vente --min 5000") or a plain
sentence ("où est ma chasse ?", "combien j'ai de gils"). Sentences are mapped to a
guide command when possible; anything else is answered by Claude (claude -p).

Run without arguments for the interactive app, or with arguments for a one-shot
answer in the shell:  ff14 priorites
"""

from __future__ import annotations

import asyncio
import difflib
import json
import os
import re
import shlex
import shutil
import sys
import time
import unicodedata
from dataclasses import dataclass
from pathlib import Path

from rich.console import Console
from rich.panel import Panel
from rich.text import Text

try:
    from . import paths
except ImportError:  # run as a plain script
    import paths

HERE = Path(__file__).resolve().parent
CLAUDE_DIR = paths.data_dir() / "assistant"


def guide_command() -> list[str]:
    """How to start the ffxiv-guide command from here (installed package, frozen .exe or source tree)."""
    if getattr(sys, "frozen", False):
        sibling = Path(sys.executable).with_name("ffxiv-guide.exe" if paths.is_windows() else "ffxiv-guide")
        return [str(sibling)]
    return [sys.executable, str(HERE / "cli.py")]

# Guide commands typed as-is ("quete 65757", "vente --min 5000").
COMMANDS = {
    "journal", "zone", "vol", "quete", "suite", "objet", "objectif", "butin", "vente", "transfo",
    "chasse", "perso", "carte", "quotidien", "hebdo", "reset", "farm", "endgame", "gils",
    "priorites", "economie", "monnaies", "contenus", "activite",
    "collection", "hauts-faits", "exploration", "peche", "mage-bleu", "triple-triade", "allies", "compagnie",
    "chocobo", "compagnons", "mirage", "reliques", "inventaire", "eureka", "bozja", "croissant", "ile",
    "cosmique", "evenements", "logement", "prix", "liquidite", "arbitrage", "investissement", "vendeur",
    "ventes", "historique", "progression", "suivi", "alertes",
}

# Plain sentences, most specific first. Each rule: regex on the normalised sentence (lower case,
# no accents), the guide commands to run (several = shown together), and a title.
INTENTS: list[tuple[str, list[list[str]], str]] = [
    (r"efface|retire la carte|enleve (les )?marqueur", [["carte", "efface"]], "Effacer la carte"),
    (r"debloque.*aujourd|aujourd.*debloque|fait aujourd|progress.*aujourd", [["progression", "aujourd'hui"]], "Progression du jour"),
    (r"progress.*semaine|cette semaine.*(fait|gagne)", [["progression", "semaine"]], "Progression de la semaine"),
    (r"progress.*mois", [["progression", "mois"]], "Progression du mois"),
    (r"historique|progression", [["progression"]], "Progression"),
    (r"monture.*(sans|pas).*(chance|luck|rng)", [["collection", "montures", "--sans-chance", "--manquants"]], "Montures sans chance"),
    (r"monture.*(facile|simple|rapide)", [["collection", "montures", "--facile", "--manquants"]], "Montures faciles"),
    (r"monture", [["collection", "montures"]], "Montures"),
    (r"mini.?familier|minion", [["collection", "mini-familiers"]], "Mini-familiers"),
    (r"emote", [["collection", "emotes"]], "Emotes"),
    (r"coiffure", [["collection", "coiffures"]], "Coiffures"),
    (r"orchestrion", [["collection", "orchestrions"]], "Orchestrions"),
    (r"collection", [["collection"]], "Collections"),
    (r"haut.?fait.*(proche|presque|bientot)", [["hauts-faits", "proches"]], "Hauts faits proches"),
    (r"haut.?fait|achievement|titre", [["hauts-faits"]], "Hauts faits"),
    (r"panorama|exploration", [["exploration"]], "Carnet d’exploration"),
    (r"poisson|peche", [["peche"]], "Pêche"),
    (r"mage bleu|sort bleu|carnaval", [["mage-bleu"]], "Mage bleu"),
    (r"triple triade|carte de triade", [["triple-triade"]], "Triple Triade"),
    (r"chasse|billet|contrat de chasse|marque|hunt", [["chasse"]], "Chasse"),
    (r"quete bleue|quetes bleues", [["zone", "toutes", "--bleues"]], "Quêtes bleues"),
    (r"(manquer|rater|perdre).*(reset|remise)|avant (le )?reset", [["quotidien"], ["hebdo"], ["reset"]], "Avant la remise à zéro"),
    (r"(gils?|argent|fric|thune).*(sans craft|sans artisanat)", [["farmgils", "--sans-craft"]], "Gils sans artisanat"),
    (r"(gils?|argent).*(solo)", [["farmgils", "--solo"]], "Gils en solo"),
    (r"(rentable|gils?).*(desync|desynchro)|desync.*(rentable|gils?)", [["farmgils", "--desync"]], "Gils en désynchronisé"),
    (r"(gagner|faire).*(gils?|argent|fric|thune)", [["farmgils"], ["gils"]], "Gagner des gils"),
    (r"arbitrage|acheter ailleurs|autre(s)? (serveur|monde)", [["arbitrage"]], "Arbitrage"),
    (r"invest", [["investissement", "1000000"]], "Investissement"),
    (r"(acheter|depenser).*(monnaie|memoquartz|sceau|insigne)|monnaie.*(acheter|depenser)", [["economie"], ["monnaies"]], "Dépenser mes monnaies"),
    (r"priorit|quoi faire|que faire|je fais quoi|conseil", [["priorites"]], "Priorités"),
    (r"aujourd|quotidien|daily|journee", [["quotidien"]], "Quotidien"),
    (r"hebdo|semaine|weekly", [["hebdo"]], "Hebdo"),
    (r"reset|remise a zero", [["reset"]], "Remises à zéro"),
    (r"hdv|vendre|tableau des ventes|rentable", [["vente"]], "Vente"),
    (r"transfo|craft|fabriqu|transformer", [["transfo"]], "Transformations"),
    (r"economie|convertir|conversion|gils par heure", [["economie"]], "Économie"),
    (r"monnaie|memoquartz|tomestone|insigne", [["monnaies"]], "Monnaies"),
    (r"grande compagnie|sceau|escadron|promotion", [["compagnie"]], "Grande Compagnie"),
    (r"peuple|tribu|allie|reputation", [["allies"]], "Peuples alliés"),
    (r"chocobo", [["chocobo"]], "Chocobo"),
    (r"relique|zodiaque|anima", [["reliques"]], "Reliques"),
    (r"mirage|prisme|bahut|glamour", [["mirage"]], "Mirages"),
    (r"eureka|eureka", [["eureka"]], "Eurêka"),
    (r"bozja|zadnor", [["bozja"]], "Bozja"),
    (r"croissant|lunule|occult", [["croissant"]], "Croissant occulté"),
    (r"ile de felicite|sanctuaire|mon ile", [["ile"]], "Île de félicité"),
    (r"cosmique|cosmic", [["cosmique"]], "Exploration cosmique"),
    (r"evenement|fete|saisonnier|collab", [["evenements"]], "Événements"),
    (r"maison|logement|parcelle|loterie", [["logement"]], "Logement"),
    (r"objectif|suivi|favori", [["suivi"]], "Objectifs suivis"),
    (r"alerte|notification", [["alertes"]], "Alertes"),
    (r"gil|riche", [["gils"]], "Gils"),
    (r"farm", [["farm"]], "Farm"),
    (r"endgame|fin de jeu", [["endgame"]], "Fin de jeu"),
    (r"debloqu|contenu", [["contenus"]], "Contenus à débloquer"),
    (r"vent|voler|\bvol\b", [["vol"]], "Vol"),
    (r"journal|en cours", [["journal"]], "Journal"),
    (r"perso|personnage|mes jobs", [["perso"]], "Personnage"),
    (r"\bzone\b|\bici\b", [["zone"]], "Zone actuelle"),
]

SHORTCUTS = [
    ("Priorités", "priorites"), ("Quotidien", "quotidien"), ("Hebdo", "hebdo"), ("Chasse", "chasse"),
    ("Vente", "vente"), ("Gils", "gils"), ("Monnaies", "monnaies"), ("Reset", "reset"),
    ("Journal", "journal"), ("Effacer carte", "carte efface"),
]

CLAUDE_PROMPT = (
    "Tu es l'assistant intégré à « ff14 », un terminal qui accompagne Final Fantasy XIV. "
    "Réponds en français, court et clair, en Markdown simple (titres courts, listes). "
    "Pour une question sans rapport avec FFXIV, réponds simplement, sans parler du guide."
)

AGENT_PROMPT = (
    "Tu es l'assistant intégré à « ff14 », un terminal qui accompagne Final Fantasy XIV. "
    "Tu peux consulter le personnage du joueur en lançant, avec l'outil Bash, uniquement la commande "
    "`{guide} --json COMMANDE [ARGUMENTS]` (rien d'autre). Commandes : {commands}. "
    "Lis d'abord ce dont tu as besoin (souvent `perso`), combine plusieurs commandes si la question le demande, "
    "et ne demande jamais au joueur une information que le guide peut lire. "
    "N'invente rien : si une donnée est « non lu » ou absente, dis-le et explique comment la rendre lisible. "
    "Garde la provenance (détecté, calculé, estimé). Ne confonds pas existant, débloqué, accessible et terminé. "
    "Réponds en français, court, en Markdown simple, avec les noms exacts du jeu et les commandes utiles entre backticks. "
    "Pour une question sans rapport avec FFXIV, réponds simplement sans lancer de commande."
)

STATUS_STYLES = {
    "fait": "bold #1e1e2e on #a6e3a1",
    "à faire": "bold #1e1e2e on #f9e2af",
    "à vérifier": "bold #1e1e2e on #89dceb",
    "en cours": "bold #1e1e2e on #cba6f7",
    "en attente": "bold #1e1e2e on #89b4fa",
    "répétable": "bold #1e1e2e on #94e2d5",
    "à lancer": "bold #1e1e2e on #fab387",
    "pas encore disponible": "#6c7086 on #313244",
}


# --------------------------------------------------------------------------- logic


def normalize(text: str) -> str:
    """Lower case without accents, for keyword matching."""
    decomposed = unicodedata.normalize("NFKD", text.lower())
    return "".join(char for char in decomposed if not unicodedata.combining(char))


def split_words(text: str) -> list[str]:
    try:
        return shlex.split(text)
    except ValueError:
        return text.split()


@dataclass
class Plan:
    """What to do with one input: guide commands, guesses, or a question for Claude."""

    label: str
    attempts: list[list[str]]  # tried in order until one succeeds (or all run when `combine`)
    question: str | None = None  # sent to Claude when the commands do not answer
    combine: bool = False  # run every command and show every answer


def plan_for(text: str, claude_ready: bool = False) -> Plan:
    words = split_words(text)
    if words and normalize(words[0]) in COMMANDS | {"farm"}:
        words[0] = normalize(words[0])
        if words[:2] == ["farm", "gils"]:
            words = ["farmgils"] + words[2:]
        return Plan(" ".join(words), [words])
    key = normalize(text)
    # Long questions are better answered by Claude, which can combine several guide commands.
    long_question = len(words) >= 7 or ("?" in text and len(words) >= 5)
    if not (long_question and claude_ready):
        for pattern, commands, label in INTENTS:
            if re.search(pattern, key):
                return Plan(label, commands, combine=len(commands) > 1)
    # A short name may be an item or a quest; anything else goes to Claude.
    short = len(words) <= 5 and "?" not in text
    attempts = [["objet", text], ["quete", text]] if short else []
    return Plan(text, attempts, question=text)


@dataclass
class Reply:
    ok: bool
    lines: list[str]
    seconds: float
    command: str = ""


async def ask_guide(args: list[str]) -> Reply:
    """Runs ffxiv-guide --json and returns its lines (or a readable error)."""
    start = time.monotonic()
    process = await asyncio.create_subprocess_exec(
        *guide_command(), "--json", *args,
        stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
        env={**os.environ, "PYTHONIOENCODING": "utf-8", "PYTHONUTF8": "1"})
    out, err = await process.communicate()
    seconds = time.monotonic() - start
    try:
        data = json.loads(out.decode("utf-8"))
        return Reply(bool(data["ok"]), [str(line) for line in data["lines"]], seconds, " ".join(args))
    except (ValueError, KeyError, TypeError):
        message = err.decode("utf-8", "replace").strip().splitlines()
        text = message[-1] if message else "Pas de réponse du guide."
        text = re.sub(r"^ffxiv-guide[^:]*: error: ", "", text)
        return Reply(False, [text], seconds, " ".join(args))


def claude_ready() -> bool:
    return shutil.which("claude") is not None


def guide_for_claude() -> str | None:
    """A guide command name Claude may run (on PATH, no spaces), or None."""
    found = shutil.which("ffxiv-guide")
    return "ffxiv-guide" if found else None


async def ask_claude(question: str, with_guide: bool = True) -> Reply:
    """Answers with claude -p. With the guide on PATH, Claude may run `ffxiv-guide --json …` and nothing else."""
    start = time.monotonic()
    claude = shutil.which("claude")
    if claude is None:
        return Reply(False, ["Claude Code n’est pas installé : les questions libres ne sont pas disponibles.",
                             "Les commandes du guide et les phrases courtes fonctionnent sans lui."], 0)
    CLAUDE_DIR.mkdir(parents=True, exist_ok=True)
    model = str(paths.settings().get("modele_ia") or "sonnet")
    guide = guide_for_claude() if with_guide and plugin_online() else None
    if guide:
        prompt = AGENT_PROMPT.replace("{guide}", guide).replace("{commands}", ", ".join(sorted(COMMANDS)))
        tools = ["--tools", "Bash", "--allowedTools", f"Bash({guide}:*)"]
    else:
        prompt, tools = CLAUDE_PROMPT, ["--tools", ""]
    process = await asyncio.create_subprocess_exec(
        claude, "-p", "--model", model, *tools, "--no-session-persistence", "--strict-mcp-config",
        "--system-prompt", prompt, question,
        cwd=CLAUDE_DIR, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE)
    try:
        out, err = await asyncio.wait_for(process.communicate(), timeout=300)
    except asyncio.TimeoutError:
        process.kill()
        return Reply(False, ["Claude n’a pas répondu en 5 minutes."], time.monotonic() - start)
    text = out.decode("utf-8", "replace").strip() or err.decode("utf-8", "replace").strip()
    return Reply(process.returncode == 0 and bool(text), [text or "Réponse vide."], time.monotonic() - start,
                 "avec le guide" if guide else "")


def plugin_online() -> bool:
    return (paths.find_bridge() / "ready").is_file()


def render(lines: list[str]) -> Text:
    """Turns guide lines into coloured text: status badges, coordinates, gils, commands."""
    result = Text()
    for index, line in enumerate(lines):
        piece = Text(line)
        if index == 0:
            piece.stylize("bold #f5e0dc")
        elif not line.startswith(" ") and (re.search(r"\(\d+\)$", line) or line.endswith(":")):
            piece.stylize("bold #f9e2af")
        for status, style in STATUS_STYLES.items():
            piece.highlight_regex(re.escape(f"[{status}]"), style)
        piece.highlight_regex(r"\(X [\d.,]+ · Y [\d.,]+\)", "#89dceb")
        piece.highlight_regex(r"[\d  ]*\d gils?", "bold #f9e2af")
        piece.highlight_regex(r"`[^`]+`", "italic #cba6f7")
        piece.highlight_regex(r"· (détecté|calculé|non lisible)", "#6c7086")
        piece.highlight_regex(r"\d+/\d+", "bold #a6e3a1")
        result.append(piece)
        if index < len(lines) - 1:
            result.append("\n")
    return result


async def answer(text: str, use_claude: bool = True) -> tuple[Plan, list[Reply], bool]:
    """Runs the plan for one input. Returns the plan, the replies and whether Claude answered."""
    plan = plan_for(text, use_claude and claude_ready())
    if not plugin_online() and plan.attempts and plan.question is None:
        return plan, [Reply(False, ["Le plugin Guide FFXIV n’est pas chargé.",
                                    "Lance le jeu, connecte ton perso et active le plugin dans /xlplugins."], 0)], False
    if plan.combine:
        replies = await asyncio.gather(*(ask_guide(command) for command in plan.attempts))
        return plan, list(replies), False
    reply = None
    for attempt in plan.attempts:
        reply = await ask_guide(attempt)
        if reply.ok:
            return plan, [reply], False
    if plan.question and use_claude:
        return plan, [await ask_claude(plan.question)], True
    if reply is None or plan.question:
        guesses = difflib.get_close_matches(normalize(text.split()[0]) if text.split() else "", sorted(COMMANDS), n=3)
        hint = f"Tu voulais peut-être : {', '.join(guesses)}." if guesses else "Tape /aide pour voir les commandes."
        reply = Reply(False, [f"Je n’ai pas compris « {text} ».", hint], 0)
    return plan, [reply], False


def card_title(plan: Plan, reply: Reply) -> str:
    if not reply.command or normalize(plan.label) == normalize(reply.command):
        return plan.label
    return f"{plan.label}  ·  {reply.command}"


# --------------------------------------------------------------------------- one-shot mode


def one_shot(argv: list[str]) -> int:
    console = Console()
    text = argv[0] if len(argv) == 1 else " ".join(shlex.quote(arg) if " " in arg else arg for arg in argv)
    with console.status("[#cba6f7]Je demande au guide…", spinner="dots"):
        plan, replies, by_claude = asyncio.run(answer(text))
    for reply in replies:
        if by_claude:
            from rich.markdown import Markdown
            body = Markdown(reply.lines[0])
        else:
            body = render(reply.lines)
        colour = "#cba6f7" if by_claude else ("#89b4fa" if reply.ok else "#f38ba8")
        title = "Claude" + (f" · {reply.command}" if reply.command else "") if by_claude else card_title(plan, reply)
        console.print(Panel(body, title=f"[bold]{title}", subtitle=f"{reply.seconds:.1f} s",
                            border_style=colour, padding=(0, 1)))
    return 0 if all(reply.ok for reply in replies) else 1


# --------------------------------------------------------------------------- interactive app


def run_app() -> None:
    from textual import on, work
    from textual.app import App, ComposeResult
    from textual.binding import Binding
    from textual.containers import Horizontal, Vertical, VerticalScroll
    from textual.suggester import SuggestFromList
    from textual.widgets import Button, Footer, Input, LoadingIndicator, Markdown, Static

    suggestions = sorted(COMMANDS | {"carte efface", "carte chasse", "zone toutes --bleues", "vente --min 5000",
                                     "priorites --objectif gils", "monnaies toutes", "/aide", "/clear", "/ia off", "/ia on"})

    welcome = (
        "## Bienvenue dans **ff14**\n"
        "Tape une commande du guide ou une phrase, puis **Entrée**.\n\n"
        "- `chasse` : ouvre la carte du jeu sur tes cibles de chasse\n"
        "- `priorites`, `quotidien`, `hebdo`, `vente`, `gils`\n"
        "- `quete Hawthorne`, `objet Minerai de cuivre`\n"
        "- une question libre (« c'est quoi le meilleur job tank ? ») : Claude répond\n\n"
        "`↑` `↓` historique · `Ctrl+L` effacer · `Ctrl+B` raccourcis · `Ctrl+Q` quitter"
    )

    class Prompt(Input):
        """Input with shell-like history on the up and down arrows."""

        BINDINGS = [Binding("up", "older", show=False), Binding("down", "newer", show=False)]

        def __init__(self, **kwargs):
            super().__init__(**kwargs)
            self.history: list[str] = []
            self.position = 0

        def remember(self, text: str) -> None:
            if text and (not self.history or self.history[-1] != text):
                self.history.append(text)
            self.position = len(self.history)

        def action_older(self) -> None:
            if self.history and self.position > 0:
                self.position -= 1
                self.value = self.history[self.position]
                self.cursor_position = len(self.value)

        def action_newer(self) -> None:
            if self.position < len(self.history) - 1:
                self.position += 1
                self.value = self.history[self.position]
            else:
                self.position = len(self.history)
                self.value = ""
            self.cursor_position = len(self.value)

    class GuideApp(App):
        TITLE = "ff14"
        CSS = """
        Screen { background: #11111b; }
        #top { height: 1; padding: 0 2; background: #181825; color: #cdd6f4; }
        #brand { width: 1fr; text-style: bold; color: #f5c2e7; }
        #status { width: auto; color: #a6adc8; }
        #body { height: 1fr; }
        #side { width: 22; padding: 1 1; background: #181825; border-right: tall #313244; }
        #side.hidden { display: none; }
        #side Static { color: #6c7086; margin-bottom: 1; }
        #side Button { width: 100%; min-width: 0; height: 1; border: none; margin-bottom: 1;
                       background: #1e1e2e; color: #cdd6f4; }
        #side Button:hover { background: #313244; color: #f5c2e7; }
        #chat { padding: 1 2; }
        .you { color: #89b4fa; margin: 1 0 0 0; text-style: bold; }
        .card { border: round #45475a; padding: 0 1; margin: 0 0 0 2; background: #1e1e2e;
                border-title-color: #f5c2e7; border-subtitle-color: #6c7086; height: auto; }
        .card.ok { border: round #89b4fa; }
        .card.error { border: round #f38ba8; border-title-color: #f38ba8; }
        .card.claude { border: round #cba6f7; border-title-color: #cba6f7; }
        .card Markdown { margin: 0; padding: 0; background: #1e1e2e; }
        .wait { height: 1; margin: 0 0 0 2; color: #cba6f7; }
        #prompt { margin: 0 1; border: round #45475a; background: #181825; }
        #prompt:focus { border: round #cba6f7; }
        """
        BINDINGS = [
            Binding("ctrl+l", "clear", "Effacer"),
            Binding("ctrl+b", "toggle_side", "Raccourcis"),
            Binding("f1", "help", "Aide"),
            Binding("ctrl+q", "quit", "Quitter"),
        ]

        def __init__(self):
            super().__init__()
            self.use_claude = True

        def compose(self) -> ComposeResult:
            with Horizontal(id="top"):
                yield Static("✦ ff14 · Guide FFXIV", id="brand")
                yield Static("", id="status")
            with Horizontal(id="body"):
                with Vertical(id="side"):
                    yield Static("RACCOURCIS")
                    for label, command in SHORTCUTS:
                        yield Button(label, name=command)
                yield VerticalScroll(id="chat")
            yield Prompt(placeholder="Demande quelque chose…  (chasse, vente, ou une question)", id="prompt",
                         suggester=SuggestFromList(suggestions, case_sensitive=False))
            yield Footer()

        def on_mount(self) -> None:
            self.show_markdown(welcome, "Aide", "claude")
            self.query_one("#prompt").focus()
            self.refresh_status()
            self.set_interval(45, self.refresh_status)

        # ---- status bar

        @work(exclusive=True, group="status")
        async def refresh_status(self) -> None:
            status = self.query_one("#status", Static)
            if not plugin_online():
                status.update("[#f38ba8]●[/] plugin hors ligne")
                return
            reply = await ask_guide(["perso"])
            if reply.ok and reply.lines:
                who = reply.lines[0].removeprefix("Job actuel : ").rstrip(".")
                status.update(f"[#a6e3a1]●[/] {who}" + ("" if self.use_claude else "  ·  IA coupée"))
            else:
                status.update("[#f9e2af]●[/] perso non connecté")

        # ---- chat helpers

        def chat(self) -> VerticalScroll:
            return self.query_one("#chat", VerticalScroll)

        def show_card(self, body, title: str, kind: str, subtitle: str = "") -> None:
            card = Static(body, classes=f"card {kind}")
            card.border_title = title
            card.border_subtitle = subtitle
            self.chat().mount(card)
            self.chat().scroll_end(animate=False)

        def show_markdown(self, text: str, title: str, kind: str, subtitle: str = "") -> None:
            box = Vertical(Markdown(text), classes=f"card {kind}")
            box.border_title = title
            box.border_subtitle = subtitle
            self.chat().mount(box)
            self.chat().scroll_end(animate=False)

        # ---- input

        @on(Input.Submitted, "#prompt")
        def submitted(self, event: Input.Submitted) -> None:
            text = event.value.strip()
            prompt = self.query_one("#prompt", Prompt)
            prompt.value = ""
            if not text:
                return
            prompt.remember(text)
            self.handle(text)

        @on(Button.Pressed)
        def shortcut(self, event: Button.Pressed) -> None:
            self.handle(event.button.name or "")
            self.query_one("#prompt").focus()

        def handle(self, text: str) -> None:
            lowered = normalize(text)
            if lowered in {"/aide", "/help", "aide", "help", "?"}:
                return self.action_help()
            if lowered in {"/clear", "clear", "/effacer"}:
                return self.action_clear()
            if lowered in {"/quit", "/exit", "exit", "quit"}:
                return self.exit()
            if lowered in {"/ia off", "/ia on"}:
                self.use_claude = lowered.endswith("on")
                self.show_card(Text("Questions libres envoyées à Claude : " + ("oui" if self.use_claude else "non")),
                               "Réglage", "ok")
                self.refresh_status()
                return
            self.chat().mount(Static(f"› {text}", classes="you"))
            self.run_request(text)

        @work(group="requests")
        async def run_request(self, text: str) -> None:
            waiting = Horizontal(LoadingIndicator(), classes="wait")
            self.chat().mount(waiting)
            self.chat().scroll_end(animate=False)
            plan, replies, by_claude = await answer(text, self.use_claude)
            await waiting.remove()
            for reply in replies:
                subtitle = f"{reply.seconds:.1f} s"
                if by_claude:
                    title = "Claude" + (f" · {reply.command}" if reply.command else "")
                    self.show_markdown(reply.lines[0], title, "claude" if reply.ok else "error", subtitle)
                else:
                    self.show_card(render(reply.lines), card_title(plan, reply), "ok" if reply.ok else "error", subtitle)

        # ---- actions

        def action_clear(self) -> None:
            self.chat().remove_children()

        def action_toggle_side(self) -> None:
            self.query_one("#side").toggle_class("hidden")

        def action_help(self) -> None:
            self.show_markdown(welcome, "Aide", "claude")

    GuideApp().run()


def main() -> None:
    paths.setup_console()
    if "--veille" in sys.argv[1:]:
        try:
            from . import veille
        except ImportError:
            import veille
        sys.exit(veille.run(sys.argv[1:]))
    if len(sys.argv) > 1:
        sys.exit(one_shot(sys.argv[1:]))
    run_app()


if __name__ == "__main__":
    main()
