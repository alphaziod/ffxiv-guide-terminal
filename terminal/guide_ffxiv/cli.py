#!/usr/bin/env python3
"""Interroge le plugin Guide FFXIV depuis le terminal."""
import argparse
try:
    from . import diagnostic, paths
except ImportError:  # run as a plain script
    import diagnostic
    import paths
import json
import os
from pathlib import Path
import sys
import time
from uuid import uuid4


def local_zone():
    """IANA name of the local time zone (Europe/Paris…), so the plugin shows local reset times."""
    if os.environ.get("TZ", "").strip(":"):
        return os.environ["TZ"].strip(":")
    if paths.is_windows():
        # The plugin runs on the same Windows machine: its local zone is already right.
        return None
    try:
        target = os.path.realpath("/etc/localtime")
        if "/zoneinfo/" in target:
            return target.split("/zoneinfo/", 1)[1]
        return Path("/etc/timezone").read_text(encoding="utf-8").strip() or None
    except OSError:
        return None


# Newer commands, answered by plugin modules (Plugin/Modules). Each entry:
# name → (help, options taking a value, flag options). Everything else is the free query.
MODULE_COMMANDS = {
    "collection": ("collections : montures, mini-familiers, emotes, coiffures, orchestrions, cartes, accessoires…",
                   set(), {"manquants", "sans-chance", "facile"}),
    "hauts-faits": ("hauts faits : progression, proches de la fin, récompenses", set(), {"proches", "recompenses"}),
    "exploration": ("carnet d’exploration : panoramas découverts et manquants", set(), {"manquants", "carte"}),
    "peche": ("carnet de pêche : poissons, points de pêche, conditions", set(), {"manquants", "carte"}),
    "mage-bleu": ("sorts de mage bleu appris et manquants, où les apprendre", set(), {"manquants"}),
    "triple-triade": ("cartes de Triple Triade, adversaires, tournois", set(), {"manquants"}),
    "allies": ("peuples alliés : rangs, réputation, quêtes, vendeurs", set(), set()),
    "compagnie": ("Grande Compagnie : grade, promotion, sceaux, escadron", set(), set()),
    "chocobo": ("chocobo de compagnie : niveau, compétences, bardes", set(), set()),
    "compagnons": ("compagnons de mission (Ishgard, Cristarium…) et alliés de l’Écho", set(), set()),
    "mirage": ("prisme mirage, bahut, planches et apparences", set(), {"manquants"}),
    "reliques": ("armes reliques : progression par job et étapes restantes", set(), set()),
    "inventaire": ("cherche un objet dans tous les espaces lus (sacs, arsenal, sacoche, servants…)", set(), set()),
    "eureka": ("Eurêka : niveau élémentaire, zones, monnaies, reliques", set(), set()),
    "bozja": ("Bozja : rang de résistance, zones, actions oubliées, monnaies", set(), set()),
    "croissant": ("Croissant occulté : progression, jobs fantômes, monnaies", set(), set()),
    "ile": ("Île de félicité : rang, déblocages, ressources", set(), set()),
    "cosmique": ("Exploration cosmique : progression, missions, monnaies", set(), set()),
    "evenements": ("événements saisonniers et collaborations", set(), set()),
    "logement": ("logement : loterie, prix des parcelles, conditions", set(), set()),
    "prix": ("prix d’un objet sur ton monde et les autres mondes", set(), {"hq"}),
    "liquidite": ("fréquence réelle des ventes et stabilité d’un objet", set(), {"hq"}),
    "arbitrage": ("objets à acheter ailleurs pour revendre sur ton monde", {"budget", "marge"}, set()),
    "investissement": ("objets à acheter pour revendre, selon un budget", set(), set()),
    "vendeur": ("un objet est-il moins cher chez un PNJ ?", set(), set()),
    "ventes": ("objets en vente chez tes servants et leur concurrence", set(), set()),
    "farmgils": ("méthodes de gils filtrées (farm gils --solo …)", set(), {"sans-craft", "solo", "sans-luck", "desync"}),
    "historique": ("relevés de progression enregistrés", set(), set()),
    "progression": ("ce qui a changé depuis un relevé (aujourd'hui, semaine, mois)", set(), set()),
    "suivi": ("objectifs et favoris persistants (ajoute, retire, liste)", set(), set()),
    "alertes": ("alertes du moment (servants, plafonds, remises à zéro…)", set(), set()),
    "cache": ("cache statique : construire, statut, actualiser, reconstruire, annuler", set(), set()),
}


def module_request(argv):
    """Parses a module command by hand: words go to the query, --name [value] to the options."""
    as_json = False
    words, options = [], {}
    if argv and argv[0] == "--json":
        as_json, argv = True, argv[1:]
    mode, rest = argv[0], argv[1:]
    if mode == "farm" and rest[:1] == ["gils"]:
        mode, rest = "farmgils", rest[1:]
    help_text, valued, flags = MODULE_COMMANDS[mode]
    index = 0
    while index < len(rest):
        word = rest[index]
        if word == "--json":
            as_json = True
        elif word in ("-h", "--help"):
            names = sorted([f"--{name} VALEUR" for name in valued] + [f"--{name}" for name in flags])
            print(f"ffxiv-guide {mode} [TEXTE] {' '.join(names)}\n\n{help_text}")
            sys.exit(0)
        elif word.startswith("--"):
            name = word[2:]
            if name in flags:
                options[name] = "true"
            elif name in valued and index + 1 < len(rest):
                index += 1
                options[name] = rest[index]
            else:
                print(f"ffxiv-guide {mode} : option inconnue ou sans valeur : {word}", file=sys.stderr)
                sys.exit(2)
        else:
            words.append(word)
        index += 1
    query = " ".join(words).strip()
    if len(query) > 250 or any(len(value) > 250 for value in options.values()):
        print("ffxiv-guide : texte trop long (250 caractères au plus)", file=sys.stderr)
        sys.exit(2)
    message = {"version": 1, "mode": mode, "query": query, "fuseau": local_zone()}
    if options:
        message["options"] = options
    return message, as_json


def main():
    paths.setup_console()
    argv = sys.argv[1:]
    first = next((word for word in argv if word != "--json"), None)
    if first in ("version", "diagnostic"):
        return local_command(first, "--json" in argv)
    if first in MODULE_COMMANDS or (first == "farm" and "gils" in argv[argv.index("farm") + 1:argv.index("farm") + 2]):
        message, as_json = module_request(argv)
        return exchange(message, as_json, message["mode"])
    parser = argparse.ArgumentParser(description=__doc__,
                                     epilog="Autres commandes : " + ", ".join(sorted(MODULE_COMMANDS) + ["diagnostic", "version"]) + " (ffxiv-guide NOM --help).")
    parser.add_argument("--json", action="store_true", help="affiche la réponse JSON")
    commands = parser.add_subparsers(dest="mode", required=True)
    for mode, help_text in {
        "suite": "progression dans une suite ou une catégorie de quêtes",
        "quete": "état et prérequis d’une quête précise",
        "objet": "inventaire et sources d’obtention d’un objet",
        "objectif": "comment accéder à un contenu ou obtenir une récompense",
    }.items():
        commands.add_parser(mode, help=help_text).add_argument("query", nargs="+")
    commands.add_parser("journal", help="quêtes en cours")
    loot = commands.add_parser("butin", help="objets par boss et disponibilité en désynchronisé")
    loot.add_argument("query", nargs="+", metavar="BOSS_OU_MISSION")
    loot.add_argument("--mission", metavar="NOM", help="précise la mission pour un boss présent dans plusieurs instances")
    zone = commands.add_parser("zone", help="progression et quêtes restantes par zone ou éthérite")
    zone.add_argument("query", nargs="*", metavar="ZONE", help="nom de zone, « toutes » pour le bilan global, ou vide pour la zone actuelle")
    colours = zone.add_mutually_exclusive_group()
    colours.add_argument("--bleues", dest="couleur", action="store_const", const="bleue", help="quêtes de déblocage")
    colours.add_argument("--rouges", dest="couleur", action="store_const", const="rouge", help="quêtes dont un prérequis manque")
    zone.set_defaults(couleur="toutes")
    zone.add_argument("--etherite", "--éthérite", metavar="NOM", help="filtre par éthérite de téléportation")
    flight = commands.add_parser("vol", help="vents éthérés et quêtes de vol manquants")
    flight.add_argument("query", nargs="*", metavar="ZONE", help="nom de zone, « ici » ou vide pour le bilan")
    sell = commands.add_parser("vente", help="objets de l’inventaire rentables au tableau des ventes (prix Universalis)")
    sell.add_argument("--min", dest="minimum", type=int, default=2000, metavar="GILS",
                      help="gain minimal par rapport au PNJ pour classer un objet rentable (2000 par défaut)")
    craft = commands.add_parser("transfo", help="transformer un objet en produit plus cher, avec la difficulté")
    craft.add_argument("query", nargs="*", metavar="OBJET", help="nom ou ID d’objet ; vide pour tout l’inventaire")
    commands.add_parser("chasse", help="cibles des billets de chasse en cours et où les trouver")
    commands.add_parser("perso", help="ce que le guide lit du personnage (classe de départ, jobs, compagnie…)")
    marker = commands.add_parser("carte", help="pose un marqueur sur la carte du jeu (remplace le précédent)")
    marker.add_argument("cible", choices=["quete", "objet", "vents", "chasse", "efface"],
                        help="quete NOM · objet NOM · vents [ZONE|ici] · chasse · efface")
    marker.add_argument("query", nargs="*", metavar="NOM")
    for mode, help_text in {
        "quotidien": "tableau de bord des activités quotidiennes (missions aléatoires, peuples alliés, servants…)",
        "hebdo": "tableau de bord des activités hebdomadaires (Khloé, livraisons, mémoquartz, revue de mode…)",
        "reset": "prochaines remises à zéro à l’heure locale",
        "farm": "contenus à farmer sans remise à zéro (donjons sans fond, Eurêka, Bozja, réputations, jobs…)",
        "endgame": "contenus de fin de jeu débloqués et terminés",
        "gils": "gils et pistes pour en gagner (garanti, marché, hasard)",
    }.items():
        commands.add_parser(mode, help=help_text)
    priorities = commands.add_parser("priorites", help="ce qu’il vaut le plus la peine de faire maintenant")
    priorities.add_argument("--objectif", choices=["gils", "equipement", "pgs", "experience", "montures", "completion", "deblocages"],
                            help="classe les activités selon cet objectif")
    economy = commands.add_parser("economie", help="conversions de monnaies en gils, gains nets, gils par heure, objectif financier")
    economy.add_argument("--objectif", metavar="GILS", type=int, help="montant de gils visé")
    currencies = commands.add_parser("monnaies", help="monnaies du personnage et plafonds (« toutes » pour inclure les soldes à zéro)")
    currencies.add_argument("query", nargs="*", metavar="toutes")
    contents = commands.add_parser("contenus", help="contenus non débloqués, avec la quête, le PNJ, le lieu et l’éthérite")
    contents.add_argument("query", nargs="*", metavar="TYPE", help="type de contenu (raids, défis, donjons sans fond…) ; vide pour un aperçu")
    activity = commands.add_parser("activite", help="détail d’une activité, ou la noter faite à la main")
    activity.add_argument("query", nargs="+", metavar="NOM")
    marks = activity.add_mutually_exclusive_group()
    marks.add_argument("--fait", dest="note", action="store_const", const="fait", help="note l’activité faite pour la période en cours")
    marks.add_argument("--annule", dest="note", action="store_const", const="annule", help="retire les notes de la période")
    marks.add_argument("--plus-un", dest="note", action="store_const", const="+1", help="ajoute une tentative (tickets, défis…)")
    args = parser.parse_args()

    words = list(getattr(args, "query", []))
    # "activite mini-cactpot fait" works like "--fait".
    if args.mode == "activite" and args.note is None and len(words) > 1 and words[-1] in {"fait", "annule", "+1"}:
        args.note = words.pop()
    query = " ".join(words).strip()
    optional = {"journal", "zone", "vol", "vente", "transfo", "chasse", "carte", "perso",
                "quotidien", "hebdo", "priorites", "reset", "farm", "endgame", "gils", "monnaies", "economie", "contenus"}
    if len(query) > 250 or (args.mode not in optional and not query):
        parser.error("indique un nom de 1 à 250 caractères")
    if args.mode == "carte" and args.cible in {"quete", "objet"} and not query:
        parser.error(f"indique le nom pour « carte {args.cible} »")
    message = {"version": 1, "mode": args.mode, "query": query, "fuseau": local_zone()}
    if args.mode == "chasse":
        # "chasse" always opens the game map on the remaining targets (same as "carte chasse").
        message.update({"mode": "carte", "cible": "chasse"})
    if args.mode == "carte":
        message["cible"] = args.cible
    if args.mode == "activite" and args.note:
        message["cible"] = args.note
    if args.mode in {"priorites", "economie"} and args.objectif is not None:
        if args.mode == "economie" and not 0 < args.objectif <= 999_999_999:
            parser.error("indique un objectif entre 1 et 999 999 999 gils")
        message["objectif"] = str(args.objectif)
    if args.mode == "vente":
        if not 0 <= args.minimum <= 100_000_000:
            parser.error("indique un gain minimal entre 0 et 100 000 000 gils")
        message["minimum"] = args.minimum
    if args.mode == "zone":
        etherite = args.etherite.strip() if args.etherite is not None else None
        if etherite is not None and not 0 < len(etherite) <= 250:
            parser.error("indique un nom d’éthérite de 1 à 250 caractères")
        message.update({"couleur": args.couleur, "etherite": etherite})
    if args.mode == "butin" and args.mission is not None:
        mission = args.mission.strip()
        if not 0 < len(mission) <= 250:
            parser.error("indique un nom de mission de 1 à 250 caractères")
        message["mission"] = mission

    return exchange(message, args.json, args.mode)

MARKET_MODES = {"vente", "transfo", "economie", "prix", "liquidite", "arbitrage", "investissement", "vendeur", "ventes", "farmgils"}


def send(message, mode):
    """Sends one request to the plugin. Returns the decoded answer, or raises OSError/ValueError/TimeoutError."""
    bridge = paths.find_bridge()
    if not (bridge / "ready").is_file():
        raise FileNotFoundError(f"GuideFFXIVTerminal est indisponible (dossier cherché : {bridge}). Lance le jeu et active le plugin"
                                " dans Dalamud ; pour une installation ailleurs, indique le dossier dans la variable FFXIV_GUIDE_DIR.")
    name = uuid4().hex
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
                raise TimeoutError("Aucune réponse. Vérifie que GuideFFXIVTerminal est chargé dans le jeu (ffxiv-guide diagnostic).")
            time.sleep(0.05)
        data = json.loads(reply.read_text(encoding="utf-8"))
        if not isinstance(data, dict) or type(data.get("ok")) is not bool or not isinstance(data.get("lines"), list) \
                or not all(isinstance(line, str) for line in data["lines"]):
            raise ValueError("Réponse du plugin incompatible.")
        return data
    finally:
        for path in (temporary, request, reply):
            try:
                path.unlink(missing_ok=True)
            except OSError:
                pass


def exchange(message, as_json, mode):
    """Sends one request to the plugin and prints its answer."""
    try:
        warning = diagnostic.stale_warning(paths.find_bridge())
        if warning:
            print(f"⚠ {warning}", file=sys.stderr)
        data = send(message, mode)
        if as_json:
            print(json.dumps(data, ensure_ascii=False, indent=2))
        else:
            print("\n".join(data["lines"]), file=sys.stdout if data["ok"] else sys.stderr)
        return 0 if data["ok"] else 1
    except (OSError, ValueError, TimeoutError) as error:
        message_text = str(error) if isinstance(error, FileNotFoundError) and str(error).startswith("Guide") else f"Guide FFXIV — {error}"
        print(message_text, file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130
    except BrokenPipeError:
        # Output cut by "head" or a pager: nothing to report.
        sys.stderr = open(os.devnull, "w")
        return 0


def local_command(mode, as_json):
    """`version` and `diagnostic`: answered here, even when the plugin is missing."""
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
