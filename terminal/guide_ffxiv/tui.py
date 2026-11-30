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
from dataclasses import dataclass, field
from pathlib import Path

from rich.console import Console
from rich.panel import Panel
from rich.text import Text

try:
    from . import i18n, paths
    from .commands import COMMANDS, is_effect, normalize
except ImportError:  # run as a plain script
    import i18n
    import paths
    from commands import COMMANDS, is_effect, normalize

_ = i18n._
HERE = Path(__file__).resolve().parent
CLAUDE_DIR = paths.data_dir() / "assistant"


def guide_command() -> list[str]:
    """How to start the ffxiv-guide command from here (installed package, frozen .exe or source tree)."""
    if getattr(sys, "frozen", False):
        sibling = Path(sys.executable).with_name("ffxiv-guide.exe" if paths.is_windows() else "ffxiv-guide")
        return [str(sibling)]
    return [sys.executable, str(HERE / "cli.py")]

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

def claude_prompt() -> str:
    return _("Tu es l'assistant intégré à « ff14 », un terminal qui accompagne Final Fantasy XIV. Réponds en français, court et clair, en Markdown simple (titres courts, listes). Pour une question sans rapport avec FFXIV, réponds simplement, sans parler du guide.")


def agent_prompt(guide: str, commands: str) -> str:
    return _("Tu es l'assistant intégré à « ff14 », un terminal qui accompagne Final Fantasy XIV. Tu peux consulter le personnage du joueur en lançant, avec l'outil Bash, uniquement la commande `{guide} --json COMMANDE [ARGUMENTS]` (rien d'autre). Commandes : {commands}. Lis d'abord ce dont tu as besoin (souvent `perso`), combine plusieurs commandes si la question le demande, et ne demande jamais au joueur une information que le guide peut lire. Consulte uniquement les données. N’utilise ni les marqueurs, ni les actions du cache ou du suivi. N'invente rien : si une donnée est « non lu » ou absente, dis-le et explique comment la rendre lisible. Garde la provenance (détecté, calculé, estimé). Ne confonds pas existant, débloqué, accessible et terminé. Réponds en français, court, en Markdown simple, avec les noms exacts du jeu et les commandes utiles entre backticks. Pour une question sans rapport avec FFXIV, réponds simplement sans lancer de commande.", guide=guide, commands=commands)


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


def split_words(text: str) -> list[str]:
    """Accept shell quotes and unquoted French apostrophes within words."""
    prepared = []
    quote = ""
    escaped = False
    for index, char in enumerate(text):
        if escaped:
            escaped = False
        elif char == "\\" and quote != "'":
            escaped = True
        elif quote:
            if char == quote:
                quote = ""
        elif char in ('"', "'"):
            if char == "'" and index and text[index - 1].isalnum() and text[index + 1:index + 2].isalnum():
                prepared.append("\\")
            else:
                quote = char
        prepared.append(char)
    try:
        words = shlex.split("".join(prepared))
    except ValueError:
        words = text.split()
    # A command pasted as typed in a shell ("ffxiv-guide --json carte quete 65968") is the same command:
    # the program name and --json are dropped (seen in use: it was turned into a ChatGPT prompt).
    while words and (words[0].rsplit("/", 1)[-1].rsplit("\\", 1)[-1].removesuffix(".exe") in ("ffxiv-guide", "ff14") or words[0] == "--json"):
        words = words[1:]
    return [word for word in words if word != "--json"]


PRIVATE_USE = re.compile("[\ue000-\uf8ff]")


def clean(value):
    """Game names may hold private-use icon glyphs (shown as boxes in a terminal): they are removed everywhere."""
    if isinstance(value, str):
        return PRIVATE_USE.sub("", value).strip() if PRIVATE_USE.search(value) else value
    if isinstance(value, list):
        return [clean(item) for item in value]
    if isinstance(value, dict):
        return {key: clean(item) for key, item in value.items()}
    return value


def command_text(argv) -> str:
    def quote(arg):
        if arg and not any(char.isspace() or char in "\\'\"" for char in arg):
            return arg
        return '"' + arg.replace("\\", "\\\\").replace('"', '\\"') + '"'
    return " ".join(quote(arg) for arg in argv)


@dataclass
class Plan:
    """What to do with one input: guide commands, guesses, or a question for Claude."""

    label: str
    attempts: list[list[str]]  # tried in order until one succeeds (or all run when `combine`)
    question: str | None = None  # sent to Claude when the commands do not answer
    combine: bool = False  # run every command and show every answer
    label_fr: str = ""  # the French label (compared with the command name), `label` being translated


def plan_for(text: str, claude_ready: bool = False) -> Plan:
    words = split_words(text)
    if words and normalize(words[0]) in COMMANDS:
        words[0] = normalize(words[0])
        if words[0] == "farm" and len(words) > 1 and normalize(words[1]) == "gils":
            words = ["farmgils"] + words[2:]
        elif words[0] == "farm" and len(words) > 1:
            words = ["farmdonjon"] + words[1:]
        return Plan(" ".join(words), [words])
    key = normalize(text)
    # Long questions are better answered by Claude, which can combine several guide commands.
    long_question = len(words) >= 7 or ("?" in text and len(words) >= 5)
    if not (long_question and claude_ready):
        for pattern, commands, label in INTENTS:
            if re.search(pattern, key):
                return Plan(_(label), commands, combine=len(commands) > 1, label_fr=label)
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
    data: object = None
    argv: tuple[str, ...] = ()
    extra: dict = field(default_factory=dict)   # other top-level keys of the JSON answer (e.g. `officiels`)


async def ask_guide(args: list[str], *, private_profile: bool = False) -> Reply:
    """Runs ffxiv-guide --json and returns its lines (or a readable error)."""
    start = time.monotonic()
    if private_profile:
        # Claude only has the public ffxiv-guide command. The private cockpit status is read by ff14.
        entry = [sys.executable] if getattr(sys, "frozen", False) else [sys.executable, str(HERE / "tui.py")]
        command = [*entry, "--profil-local"]
    else:
        command = [*guide_command(), "--json", *args]
    try:
        process = await asyncio.create_subprocess_exec(
            *command,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
            env={**os.environ, "PYTHONIOENCODING": "utf-8", "PYTHONUTF8": "1"})
        try:
            out, err = await process.communicate()
        except asyncio.CancelledError:
            if process.returncode is None:
                process.kill()
            await process.communicate()
            raise
    except OSError as error:
        return Reply(False, [_("Impossible de lancer le guide : {error}", error=error)], 0, " ".join(args), argv=tuple(args))
    seconds = time.monotonic() - start
    try:
        data = json.loads(out.decode("utf-8"))
        return Reply(bool(data["ok"]), [clean(str(line)) for line in data["lines"]], seconds, " ".join(args),
                     clean(data.get("data")), tuple(args),
                     {key: clean(value) for key, value in data.items() if key not in ("ok", "lines", "data")})
    except (ValueError, KeyError, TypeError):
        message = err.decode("utf-8", "replace").strip().splitlines()
        text = message[-1] if message else _("Pas de réponse du guide.")
        text = re.sub(r"^ffxiv-guide[^:]*: error: ", "", text)
        return Reply(False, [text], seconds, " ".join(args), argv=tuple(args))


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
        return Reply(False, [_("Claude Code n’est pas installé : les questions libres ne sont pas disponibles."),
                             _("Les commandes du guide et les phrases courtes fonctionnent sans lui.")], 0)
    CLAUDE_DIR.mkdir(parents=True, exist_ok=True)
    model = str(paths.settings().get("modele_ia") or "sonnet")
    guide = guide_for_claude() if with_guide and plugin_online() else None
    if guide:
        prompt = agent_prompt(guide, ", ".join(sorted(COMMANDS)))
        tools = ["--tools", "Bash", "--allowedTools", f"Bash({guide} --json:*)"]
    else:
        prompt, tools = claude_prompt(), ["--tools", ""]
    process = await asyncio.create_subprocess_exec(
        claude, "-p", "--model", model, *tools, "--no-session-persistence", "--strict-mcp-config",
        "--system-prompt", prompt, question,
        cwd=CLAUDE_DIR, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
        env={**os.environ, "FFXIV_GUIDE_ASSISTANT_READ_ONLY": "1"})
    try:
        out, err = await asyncio.wait_for(process.communicate(), timeout=300)
    except (asyncio.TimeoutError, asyncio.CancelledError) as error:
        if process.returncode is None:
            process.kill()
        await process.communicate()
        if isinstance(error, asyncio.CancelledError):
            raise
        return Reply(False, [_("Claude n’a pas répondu en 5 minutes.")], time.monotonic() - start)
    text = out.decode("utf-8", "replace").strip() or err.decode("utf-8", "replace").strip()
    if process.returncode != 0 or not text:
        return Reply(False, [claude_error(text)], time.monotonic() - start, _("avec le guide") if guide else "")
    return Reply(True, [text], time.monotonic() - start, _("avec le guide") if guide else "")


def claude_error(text: str) -> str:
    """A clear French message for Claude failures (the local guide keeps working)."""
    key = text.casefold()
    if any(word in key for word in ("usage limit", "rate limit", "quota", "limit reached", "too many requests", "429")):
        reason = _("quota de Claude atteint pour le moment")
    elif any(word in key for word in ("overloaded", "529", "503", "unavailable")):
        reason = _("Claude est surchargé ou indisponible")
    elif any(word in key for word in ("login", "logged in", "authenticat", "api key", "401")):
        reason = _("Claude Code n’est pas connecté (lance `claude` une fois pour te connecter)")
    elif any(word in key for word in ("network", "connection", "timed out", "timeout", "enotfound", "getaddrinfo")):
        reason = _("pas de connexion à Claude")
    else:
        reason = _("Claude n’a pas pu répondre") + (f" ({text.splitlines()[0][:120]})" if text else "")
    return _("{reason}. Toutes les fonctions locales du guide restent disponibles : commandes, phrases courtes, recherche (Ctrl+K).",
             reason=f"{reason[:1].upper()}{reason[1:]}")


COMMAND_IN_TEXT = re.compile(r"`(?:ffxiv-guide\s+(?:--json\s+)?)?([a-z][a-z-]+(?:\s+[^`\n]{0,60})?)`")


def commands_in(text: str) -> list[tuple[str, ...]]:
    """Guide commands quoted in an answer (between backticks), as argument lists, without duplicates."""
    found = []
    for match in COMMAND_IN_TEXT.finditer(text):
        words = split_words(match.group(1))
        if words and normalize(words[0]) in COMMANDS and COMMANDS[normalize(words[0])].kind != "local":
            argv = tuple([normalize(words[0]), *words[1:]])
            if argv not in found:
                found.append(argv)
    return found[:12]


def plugin_online() -> bool:
    return (paths.find_bridge() / "ready").is_file()


def render(lines: list[str]) -> Text:
    """Turns guide lines into coloured text: status badges, coordinates, gils, commands."""
    result = Text()
    provenance = "|".join(re.escape(word) for key in ("détecté", "calculé", "non lisible") for word in i18n.forms(key))
    for index, line in enumerate(lines):
        piece = Text(line)
        if index == 0:
            piece.stylize("bold #f5e0dc")
        elif not line.startswith(" ") and (re.search(r"\(\d+\)$", line) or line.endswith(":")):
            piece.stylize("bold #f9e2af")
        for status, style in STATUS_STYLES.items():
            for form in i18n.forms(status):
                piece.highlight_regex(re.escape(f"[{form}]"), style)
        piece.highlight_regex(r"\(X [\d.,]+ · Y [\d.,]+\)", "#89dceb")
        piece.highlight_regex(r"[\d  ]*\d gils?", "bold #f9e2af")
        piece.highlight_regex(r"`[^`]+`", "italic #cba6f7")
        piece.highlight_regex(r"· (" + provenance + ")", "#6c7086")
        piece.highlight_regex(r"\d+/\d+", "bold #a6e3a1")
        result.append(piece)
        if index < len(lines) - 1:
            result.append("\n")
    return result


PRICE_WORDS = ("prix", "acheter", "achat", "vendre", "vente", "gil", "marche", "moins cher", "rentable", "cout")


def assistant_mode() -> str:
    """Free questions: "chatgpt" (default: a ready-to-paste prompt, nothing is sent) or "claude" (claude -p)."""
    return "claude" if str(paths.settings().get("assistant") or "chatgpt") == "claude" else "chatgpt"


async def chatgpt_prompt(question: str, context: list[Reply] | None = None) -> Reply:
    """A prompt for ChatGPT, to copy and paste: the question plus the guide's data read in the game. Nothing is sent."""
    start = time.monotonic()
    sections: list[tuple[str, list[str]]] = []
    online = plugin_online()
    if online:
        profile = await ask_guide(["perso"], private_profile=True)
        # Job, zone, data center: useful for prices and travel. The character's name is never included.
        markers = [*i18n.forms("Job actuel : "), *i18n.forms("Monde d’origine : ")]
        kept = [line for line in profile.lines if any(line.startswith(form) for form in markers)] if profile.ok else []
        if kept:
            sections.append((_("Mon personnage"), kept))
        try:
            from .search import NAMES
        except ImportError:
            from search import NAMES
        key = normalize(question)
        for kind, identifier, name in NAMES.names_in(question):
            commands = [["objet", str(identifier)]] if kind == "objet" else [["quete", str(identifier)]]
            if kind == "objet" and any(word in key for word in PRICE_WORDS):
                commands.append(["prix", str(identifier)])
            for command in commands:
                reply = await ask_guide(command)
                if reply.ok:
                    sections.append((_("Guide FFXIV — ffxiv-guide {command} ({name})", command=" ".join(command), name=name), reply.lines[:60]))
    for reply in context or []:
        if reply.ok and reply.command and reply.lines:
            sections.append((_("Page ouverte dans le guide — ffxiv-guide {command}", command=reply.command), reply.lines[:60]))
    moment = time.strftime("%d/%m/%Y %H:%M")
    parts = [
        _("Tu m’aides sur Final Fantasy XIV (client français, serveurs européens). Réponds en français, court et concret."),
        _("Les données ci-dessous viennent de mon outil « Guide FFXIV Terminal », lues dans le jeu le {moment}. Appuie-toi d’abord sur elles ; si tu complètes avec tes connaissances, dis-le et signale ce qui a pu changer depuis.", moment=moment),
        _("S’il te manque une donnée, demande-moi de lancer une commande `ffxiv-guide …` et de te coller le résultat (commandes : {commandes}).",
          commandes=", ".join(sorted(name for name, command in COMMANDS.items() if command.kind != "local"))),
        "",
        _("Ma question : {question}", question=question),
    ]
    if not online:
        parts += ["", _("(Le jeu n’est pas lancé : aucune donnée du guide n’est jointe.)")]
    for title, lines in sections:
        parts += ["", f"### {title}", *lines]
    prompt = "\n".join(parts)
    return Reply(True, [prompt], time.monotonic() - start, _("prompt ChatGPT"), None, (), {"prompt": prompt})


async def answer(text: str, use_claude: bool = True, context: list[Reply] | None = None) -> tuple[Plan, list[Reply], bool]:
    """Runs the plan for one input. Returns the plan, the replies and whether an assistant (Claude, or the
    ChatGPT prompt) answered. In "chatgpt" mode nothing is sent anywhere: the prompt is shown to be copied."""
    chatgpt = assistant_mode() == "chatgpt"
    plan = plan_for(text, chatgpt or (use_claude and claude_ready()))
    effects = [args for args in plan.attempts if is_effect(args)]
    if effects and plan.question is None:
        # Une phrase libre ne déclenche jamais d'action (« comment effacer une note » ≠ effacer la carte) : on propose seulement.
        commands = " · ".join(" ".join(args) for args in effects)
        return plan, [Reply(False, [_("Cette phrase lancerait une action : {commande}.", commande=commands),
                                    _("Tape la commande exacte si c’est bien ce que tu veux.")], 0)], False
    if (plan.attempts and plan.question is None
            and all(COMMANDS[args[0]].kind != "local" for args in plan.attempts) and not plugin_online()):
        return plan, [Reply(False, [_("Le plugin Guide FFXIV n’est pas chargé."),
                                    _("Lance le jeu, connecte ton perso et active le plugin dans /xlplugins.")], 0)], False
    if plan.combine:
        replies = await asyncio.gather(*(ask_guide(command) for command in plan.attempts))
        return plan, list(replies), False
    reply = None
    for attempt in plan.attempts:
        reply = await ask_guide(attempt)
        if reply.ok:
            return plan, [reply], False
    if chatgpt and (plan.question or reply is None):
        # Anything the guide cannot answer becomes a prompt to paste into ChatGPT (nothing is sent from here).
        return plan, [await chatgpt_prompt(plan.question or text, context)], True
    if plan.question and use_claude:
        return plan, [await ask_claude(plan.question)], True
    if reply is None or plan.question:
        guesses = difflib.get_close_matches(normalize(text.split()[0]) if text.split() else "", sorted(COMMANDS), n=3)
        hint = _("Tu voulais peut-être : {liste}.", liste=", ".join(guesses)) if guesses else _("Tape /aide pour voir les commandes.")
        reply = Reply(False, [_("Je n’ai pas compris « {text} ».", text=text), hint], 0)
    return plan, [reply], False


def card_title(plan: Plan, reply: Reply) -> str:
    if not reply.command or normalize(plan.label_fr or plan.label) == normalize(reply.command):
        return plan.label
    return f"{plan.label}  ·  {reply.command}"


# --------------------------------------------------------------------------- one-shot mode


def copy_text(text: str) -> bool:
    """Puts text in the system clipboard with the system's own tool. False when none is available."""
    import subprocess
    for command in (["wl-copy"], ["xclip", "-selection", "clipboard"], ["xsel", "--clipboard", "--input"], ["pbcopy"], ["clip"]):
        if shutil.which(command[0]):
            try:
                subprocess.run(command, input=text.encode("utf-8"), check=True, timeout=5,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
                return True
            except (OSError, subprocess.SubprocessError):
                continue
    return False


def one_shot(argv: list[str]) -> int:
    console = Console()
    text = argv[0] if len(argv) == 1 else command_text(argv)
    with console.status("[#cba6f7]" + _("Je demande au guide…"), spinner="dots"):
        plan, replies, by_claude = asyncio.run(answer(text))
    for reply in replies:
        if reply.extra.get("prompt"):
            # ChatGPT prompt: printed raw (no frame), so it can be selected and copied as is.
            copied = copy_text(reply.extra["prompt"])
            console.print(Text(_("Prompt pour ChatGPT — {etat} ; rien n’a été envoyé.",
                                 etat=_("copié dans le presse-papiers") if copied else _("à copier ci-dessous")), style="bold #8fe3a9"))
            print(reply.extra["prompt"])
            continue
        if by_claude:
            from rich.markdown import Markdown
            body = Markdown(reply.lines[0])
        else:
            body = render(reply.lines)
        colour = "#cba6f7" if by_claude else ("#89b4fa" if reply.ok else "#f38ba8")
        title = "Claude" + (f" · {reply.command}" if reply.command else "") if by_claude else card_title(plan, reply)
        console.print(Panel(body, title=Text(title, style="bold"), subtitle=f"{reply.seconds:.1f} s",
                            border_style=colour, padding=(0, 1)))
    return 0 if all(reply.ok for reply in replies) else 1


# --------------------------------------------------------------------------- interactive app


def run_app() -> None:
    if __package__:
        from .cockpit import Cockpit
    else:
        from cockpit import Cockpit
    Cockpit().run()


def main() -> None:
    paths.setup_console()
    sys.argv[1:] = i18n.take_option(sys.argv[1:])   # --langue fr|en|de|ja, inherited by the CLI subprocesses
    if sys.argv[1:] == ["--profil-local"]:
        if __package__:
            from . import cli
        else:
            import cli
        sys.exit(cli.exchange({"version": 1, "mode": "perso", "query": "", "fuseau": cli.local_zone(),
                               "options": {"identite": "true"}}, True, "perso"))
    if "--veille" in sys.argv[1:]:
        try:
            from . import veille
        except ImportError:
            import veille
        sys.exit(veille.run(sys.argv[1:]))
    if sys.argv[1:] in (["--help"], ["-h"]):
        print(_("ff14 [COMMANDE ou QUESTION] · sans argument, ouvre l’application.") + "\n"
              + _("ff14 --veille · suit les alertes (notifications).") + "\n"
              + _("Dans l’application : Ctrl+K recherche tout, F8 efface les marqueurs, Alt+← revient, F1 aide.") + "\n"
              + _("ffxiv-guide --help · documentation de la ligne de commande et du JSON."))
        return
    if len(sys.argv) > 1:
        sys.exit(one_shot(sys.argv[1:]))
    run_app()


if __name__ == "__main__":
    main()
