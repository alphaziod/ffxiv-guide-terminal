#!/usr/bin/env python3
"""Interroge le plugin Guide FFXIV depuis le terminal."""
import argparse
import re
try:
    from . import diagnostic, i18n, paths
    from .commands import COMMANDS, is_effect, normalize
except ImportError:  # run as a plain script
    import diagnostic
    import i18n
    import paths
    from commands import COMMANDS, is_effect, normalize
import json
import os
from pathlib import Path
import sys
import time
from uuid import uuid4

_ = i18n._


class BridgeMissing(FileNotFoundError):
    """The plugin's dialogue folder is not there (the message is shown as is)."""


def spaced(number: int) -> str:
    """1234567 → "1 234 567" (a plain space between thousands, whatever the language)."""
    return f"{number:,}".replace(",", " ")


def local_zone():
    """IANA name of the local time zone (Europe/Paris…), so the plugin shows local reset times."""
    if paths.is_windows():
        # The plugin runs on the same Windows machine: its local zone is already right (even if TZ is set).
        return None
    if os.environ.get("TZ", "").strip(":"):
        return os.environ["TZ"].strip(":")
    try:
        target = os.path.realpath("/etc/localtime")
        if "/zoneinfo/" in target:
            return target.split("/zoneinfo/", 1)[1]
        return Path("/etc/timezone").read_text(encoding="utf-8").strip() or None
    except OSError:
        return None


def command_parser(command, parser):
    """Define the CLI from the same metadata used for forms and help in ff14."""
    if command.fixed_choice:
        parser.add_argument("cible", choices=command.fixed_choice)
    if command.query:
        parser.add_argument("query", nargs="+" if command.required else "*", metavar=command.query)
    groups = {}
    for option in command.options:
        group = parser
        if option.group:
            if option.group not in groups:
                groups[option.group] = parser.add_mutually_exclusive_group()
            group = groups[option.group]
        names = [option.flag] + ([option.alias] if option.alias else [])
        kwargs = {"help": option.label}
        if option.dest:
            kwargs["dest"] = option.dest
        if not (option.constant or option.value):
            kwargs["action"] = "store_true"
        if option.constant:
            kwargs.update(action="store_const", const=option.constant)
        if option.value:
            kwargs["metavar"] = option.value
        if option.value == "GILS":
            kwargs["type"] = int
        if option.default is not None:
            kwargs["default"] = option.default
        if option.choices:
            kwargs["choices"] = option.choices
        group.add_argument(*names, **kwargs)
    if command.name == "zone":
        parser.set_defaults(couleur="toutes")


def module_request(argv):
    """Parses a module command by hand: words go to the query, --name [value] to the options."""
    as_json = False
    words, options = [], {}
    if argv and argv[0] == "--json":
        as_json, argv = True, argv[1:]
    mode, rest = argv[0], argv[1:]
    if mode == "farm" and rest[:1] == ["gils"]:
        mode, rest = "farmgils", rest[1:]
    elif mode == "farm":   # farm doma · farm stop · farm etat
        mode = "farmdonjon"
    command = COMMANDS[mode]
    declared = {option.key: option for option in command.options}
    index = 0
    while index < len(rest):
        word = rest[index]
        if word == "--json":
            as_json = True
        elif word in ("-h", "--help"):
            print(f"ffxiv-guide {command.usage}\n\n{command.help}")
            sys.exit(0)
        elif word.startswith("--"):
            name = word[2:]
            option = declared.get(name)
            if option and not option.value:
                options[name] = "true"
            elif option and index + 1 < len(rest):
                index += 1
                options[name] = rest[index]
            else:
                print(_("ffxiv-guide {mode} : option inconnue ou sans valeur : {word}", mode=mode, word=word), file=sys.stderr)
                sys.exit(2)
        else:
            words.append(word)
        index += 1
    query = " ".join(words).strip()
    if len(query) > 250 or any(len(value) > 250 for value in options.values()):
        print(_("ffxiv-guide : texte trop long (250 caractères au plus)"), file=sys.stderr)
        sys.exit(2)
    message = {"version": 1, "mode": mode, "query": query, "fuseau": local_zone()}
    if options:
        message["options"] = options
    return message, as_json


def main():
    paths.setup_console()
    sys.argv[1:] = i18n.take_option(sys.argv[1:])   # --langue fr|en|de|ja, for this process and its children
    argv = sys.argv[1:]
    first = next((word for word in argv if word != "--json"), None)
    command = COMMANDS.get(first)
    if command and command.kind == "local":
        if "--help" in argv or "-h" in argv:
            print(f"ffxiv-guide {command.usage}\n\n{command.help}")
            sys.exit(0)
        words = [word for word in argv if word != "--json"]
        if os.environ.get("FFXIV_GUIDE_ASSISTANT_READ_ONLY") == "1" and (is_effect(words) or "--forcer" in words):
            # Commandes locales à effet (vider la liste, arrêter le suivi…) : jamais depuis l'assistant (audit du 30/11).
            message = _("Cette action doit être lancée directement depuis ff14.")
            print(json.dumps({"ok": False, "lines": [message]}, ensure_ascii=False) if "--json" in argv else message,
                  file=sys.stdout if "--json" in argv else sys.stderr)
            return 1
        return local_command(first, "--json" in argv, argv)
    if (command and command.kind == "module") or (first == "farm" and [word for word in argv[argv.index("farm") + 1:] if word != "--json"]):
        message, as_json = module_request(argv)
        return exchange(message, as_json, message["mode"])
    if "--coord" in sys.argv:
        # carte zone "Solution Neuf" --coord 22.3 16.7 → the two numbers end the name: "Solution Neuf 22.3 16.7".
        at = sys.argv.index("--coord")
        values = sys.argv[at + 1:at + 3]
        del sys.argv[at:at + 3]
        sys.argv.extend(values)
    parser = argparse.ArgumentParser(description=_("Interroge le plugin Guide FFXIV depuis le terminal."))
    parser.add_argument("--json", action="store_true", help=_("affiche la réponse JSON"))
    commands = parser.add_subparsers(dest="mode", required=True)
    for command in COMMANDS.values():
        subparser = commands.add_parser(command.name, help=command.help, description=command.help)
        if command.kind == "core":
            command_parser(command, subparser)
    args = parser.parse_args()

    words = list(getattr(args, "query", []))
    # "activite mini-cactpot fait" works like "--fait".
    if args.mode == "activite" and args.note is None and len(words) > 1 and words[-1] in {"fait", "annule", "+1"}:
        args.note = words.pop()
    query = " ".join(words).strip()
    if len(query) > 250 or (COMMANDS[args.mode].required and not query):
        parser.error(_("indique un nom de 1 à 250 caractères"))
    if args.mode == "carte" and args.cible in {"quete", "objet", "zone"} and not query:
        parser.error(_("indique le nom pour « carte {cible} »", cible=args.cible))
    message = {"version": 1, "mode": args.mode, "query": query, "fuseau": local_zone()}
    if args.mode == "chasse" and getattr(args, "liste", False):
        # The bills themselves (rewards, currency, vendors), without touching the game map.
        message["options"] = {"liste": "true"}
    elif args.mode == "chasse":
        # "chasse" always opens the game map on the remaining targets (same as "carte chasse").
        message.update({"mode": "carte", "cible": "chasse"})
    if args.mode == "carte":
        message["cible"] = args.cible
    if args.mode == "activite" and args.note:
        message["cible"] = args.note
    if args.mode in {"priorites", "economie"} and args.objectif is not None:
        if args.mode == "economie" and not 0 < args.objectif <= 999_999_999:
            parser.error(_("indique un objectif entre 1 et 999 999 999 gils"))
        message["objectif"] = str(args.objectif)
    if args.mode == "vente":
        if not 0 <= args.minimum <= 100_000_000:
            parser.error(_("indique un gain minimal entre 0 et 100 000 000 gils"))
        message["minimum"] = args.minimum
    if args.mode == "zone":
        etherite = args.etherite.strip() if args.etherite is not None else None
        if etherite is not None and not 0 < len(etherite) <= 250:
            parser.error(_("indique un nom d’éthérite de 1 à 250 caractères"))
        message.update({"couleur": args.couleur, "etherite": etherite})
    if args.mode == "butin" and args.mission is not None:
        mission = args.mission.strip()
        if not 0 < len(mission) <= 250:
            parser.error(_("indique un nom de mission de 1 à 250 caractères"))
        message["mission"] = mission

    return exchange(message, args.json, args.mode)

MARKET_MODES = {"vente", "transfo", "economie", "prix", "liquidite", "arbitrage", "investissement", "vendeur", "ventes", "farmgils"}


def send(message, mode):
    """Sends one request to the plugin. Returns the decoded answer, or raises OSError/ValueError/TimeoutError."""
    bridge = paths.find_bridge()
    if not (bridge / "ready").is_file():
        raise BridgeMissing(_("GuideFFXIVTerminal est indisponible (dossier cherché : {bridge}). Lance le jeu et active le plugin dans Dalamud ; pour une installation ailleurs, indique le dossier dans la variable FFXIV_GUIDE_DIR.", bridge=bridge))
    name = uuid4().hex
    message = {**message, "langue": message.get("langue") or i18n.current()}   # answers in the chosen language
    request = bridge / "requests" / (name + ".json")
    temporary = request.with_suffix(".tmp")
    reply = bridge / "replies" / request.name
    try:
        with os.fdopen(os.open(temporary, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600), "w", encoding="utf-8") as file:
            json.dump(message, file, ensure_ascii=False)
        temporary.replace(request)
        # Market commands wait for Universalis, and the first command of a session builds the indexes.
        deadline = time.monotonic() + (90 if mode in MARKET_MODES else 45)
        while not reply.is_file():
            if time.monotonic() >= deadline or not (bridge / "ready").is_file():
                raise TimeoutError(_("Aucune réponse. Vérifie que GuideFFXIVTerminal est chargé dans le jeu (ffxiv-guide diagnostic)."))
            time.sleep(0.05)
        data = json.loads(reply.read_text(encoding="utf-8"))
        if not isinstance(data, dict) or type(data.get("ok")) is not bool or not isinstance(data.get("lines"), list) \
                or not all(isinstance(line, str) for line in data["lines"]):
            raise ValueError(_("Réponse du plugin incompatible."))
        return data
    finally:
        for path in (temporary, request, reply):
            try:
                path.unlink(missing_ok=True)
            except OSError:
                pass


def assistant_read_only(message):
    mode = message["mode"]
    words = re.findall(r"[^\W_]+", normalize(message["query"]))
    if is_effect([mode, *message["query"].split()]):   # toute commande à effet (règle commune de commands.py)
        return False
    if mode == "carte" or (mode == "chasse" and (message.get("options") or {}).get("liste") != "true") \
            or (mode == "activite" and message.get("cible")):
        return False
    if mode == "farmdonjon" and words[:1] not in ([], ["etat"], ["statut"], ["status"]):
        return False
    if mode == "suivi" and words[:1] not in ([], ["liste"], ["list"]):
        return False
    if mode == "cache" and words[:1] not in ([], ["statut"], ["etat"]):
        return False
    if mode in {"peche", "exploration"} and ("carte" in words or message.get("options", {}).get("carte")):
        return False
    return True


def exchange(message, as_json, mode):
    """Sends one request to the plugin and prints its answer."""
    if os.environ.get("FFXIV_GUIDE_ASSISTANT_READ_ONLY") == "1" and not assistant_read_only(message):
        lines = [_("Cette action doit être lancée directement depuis ff14.")]
        if as_json:
            print(json.dumps({"ok": False, "lines": lines}, ensure_ascii=False))
        else:
            print(lines[0], file=sys.stderr)
        return 1
    try:
        warning = diagnostic.stale_warning(paths.find_bridge())
        if warning:
            print(f"⚠ {warning}", file=sys.stderr)
        data = send(message, mode)
        if mode == "evenements" and data.get("ok"):
            data = with_official_events(data)
        if mode == "farmgils" and data.get("ok"):
            data = with_farm_tracking(data, message)
        if as_json:
            print(json.dumps(data, ensure_ascii=False, indent=2))
        else:
            print("\n".join(data["lines"]), file=sys.stdout if data["ok"] else sys.stderr)
        return 0 if data["ok"] else 1
    except (OSError, ValueError, TimeoutError) as error:
        message_text = str(error) if isinstance(error, BridgeMissing) else _("Guide FFXIV — {error}", error=error)
        print(message_text, file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130
    except BrokenPipeError:
        # Output cut by "head" or a pager: nothing to report.
        sys.stderr = open(os.devnull, "w")
        return 0


def with_farm_tracking(data: dict, message: dict) -> dict:
    """`farmgils`: what the current farm session has brought so far, when one runs (key `suivi`, data unchanged)."""
    try:
        from . import farmsuivi
    except ImportError:
        import farmsuivi
    if farmsuivi.load() is None:
        return {**data, "suivi": None}
    try:
        reply = send({"version": 1, "mode": "gils", "query": "", "fuseau": message.get("fuseau") or local_zone()}, "gils")
    except (OSError, ValueError, TimeoutError):
        return data
    balance = (reply.get("data") or {}).get("gils") if isinstance(reply.get("data"), dict) else None
    if not isinstance(balance, int):
        return data
    info = farmsuivi.record(balance)
    return {**data, "lines": [*farmsuivi.text(info), *data.get("lines", [])], "suivi": info} if info else data


def with_official_events(data: dict) -> dict:
    """`evenements`: the game's festivals, then the official announcements (collaborations are not festivals)."""
    from datetime import datetime, timezone
    try:
        from . import lodestone
    except ImportError:
        import lodestone
    try:
        lines, events = lodestone.official_events(lodestone.Lodestone().snapshot, datetime.now(timezone.utc))
    except (OSError, ValueError):
        return data
    # `data` keeps its format (the game's festivals); the announcements go in their own key.
    return {**data, "lines": [*data.get("lines", []), *lines], "officiels": events}


def home_world():
    """Home world name: from the running plugin when it answers, else from the settings ("monde"), else ""."""
    configured = str(paths.settings().get("monde") or "")
    if configured or not (paths.find_bridge() / "ready").is_file():
        return configured
    try:
        reply = send({"version": 1, "mode": "perso", "query": "", "fuseau": local_zone()}, "perso")
    except (OSError, ValueError, TimeoutError):
        return ""
    line = next((line for line in reply.get("lines", []) if any(line.startswith(form) for form in i18n.forms("Monde d’origine : "))), "")
    match = re.search(r"[:：]\s*([^(（.。]+?)\s*(?:\(|（|\.$|。$)", line)
    return match.group(1).strip() if match else ""


def local_command(mode, as_json, argv=()):
    """`version`, `diagnostic` and `actualites`: answered here, even when the plugin is missing."""
    if mode == "gainfarm":
        try:
            from . import farmsuivi
        except ImportError:
            import farmsuivi
        words = [word for word in argv if word not in ("--json", "gainfarm")]
        action = (words[0] if words else "").casefold()
        if action in ("demarre", "démarre", "start"):
            reply = send({"version": 1, "mode": "gils", "query": "", "fuseau": local_zone()}, "gils")
            balance = (reply.get("data") or {}).get("gils") if isinstance(reply.get("data"), dict) else None
            if not isinstance(balance, int):
                ok, lines = False, [_("Solde de gils non lu : lance le jeu et connecte ton personnage.")]
            else:
                farmsuivi.start(balance)
                ok, lines = True, [_("Suivi du farm démarré à {solde} gils.", solde=spaced(balance))]
        elif action in ("arrete", "arrête", "stop"):
            farmsuivi.save(None)
            ok, lines = True, [_("Suivi du farm arrêté.")]
        else:
            state = farmsuivi.load()
            ok, lines = True, [_("Suivi du farm : en cours. (`gainfarm demarre` / `gainfarm arrete`)") if state
                               else _("Suivi du farm : arrêté. (`gainfarm demarre` / `gainfarm arrete`)")]
        print(json.dumps({"ok": ok, "lines": lines}, ensure_ascii=False) if as_json else "\n".join(lines))
        return 0 if ok else 1
    if mode == "liste":
        try:
            from . import wishlist
        except ImportError:
            import wishlist
        words = [word for word in argv if word not in ("--json", "liste")]
        ok, lines, values = wishlist.run(words)
        if as_json:
            print(json.dumps({"ok": ok, "lines": lines, "data": {"objets": values}}, ensure_ascii=False, indent=2))
        else:
            print("\n".join(lines))
        return 0 if ok else 1
    if mode == "actualites":
        from datetime import datetime, timezone
        try:
            from . import lodestone
        except ImportError:
            import lodestone
        news = lodestone.Lodestone()
        snapshot = news.refresh(force="--forcer" in argv)
        lines, data = lodestone.report(snapshot, datetime.now(timezone.utc), home_world())
        ok = bool(snapshot.entries)
        if not ok:
            lines.append(_("Aucune actualité disponible : le Lodestone ne répond pas et aucune copie n’est en cache."))
        if as_json:
            print(json.dumps({"ok": ok, "lines": lines, "data": data}, ensure_ascii=False, indent=2))
        else:
            print("\n".join(lines))
        return 0 if ok else 1
    def ask(args):
        start = time.monotonic()
        try:
            data = send({"version": 1, "mode": args[0], "query": " ".join(args[1:]), "fuseau": local_zone()}, args[0])
            return data["ok"], data["lines"], time.monotonic() - start
        except (OSError, ValueError, TimeoutError) as error:
            return False, [str(error)], time.monotonic() - start
    if mode == "version":
        lines, data = diagnostic.version_lines()
        ok = True
    else:
        lines, data, ok = diagnostic.report(ask)
    if as_json:
        print(json.dumps({"ok": ok, "lines": lines, "data": data}, ensure_ascii=False, indent=2))
    else:
        print("\n".join(lines))
    return 0 if ok else 1

if __name__ == "__main__":
    sys.exit(main())
