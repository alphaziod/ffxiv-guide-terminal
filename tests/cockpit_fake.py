"""A fake plugin for cockpit tests: real reply shapes (fixtures captured from the game data) behind
the same `tui.ask_guide` the cockpit uses, plus a temporary bridge folder for connect/disconnect."""

import asyncio
import json
import tempfile
from datetime import datetime, timedelta, timezone
from pathlib import Path
from unittest.mock import patch

FIXTURES = Path(__file__).resolve().parent / "fixtures"


def fixture(name):
    return json.loads((FIXTURES / f"{name}.json").read_text(encoding="utf-8"))


def activity(key, name, state, progress, reset=None, counter=None):
    return {"cle": key, "nom": name, "categorie": "Test", "etat": state, "fiabilite": "détecté", "progression": progress,
            "reset": reset, "resetLocal": None, "valeur": 3, "dureeMinutes": 20, "gain": "PGS", "commentFaire": "Guichet du Gold Saucer.",
            "compteur": counter}


# The fixtures are the Lodestone feeds of 28 Nov. 2026; reports are computed at this fixed moment.
NEWS_NOW = datetime(2026, 11, 28, 12, 0, tzinfo=timezone.utc)


def lodestone_snapshot():
    from guide_ffxiv import lodestone
    snapshot = lodestone.Snapshot("fr", fetched=NEWS_NOW.timestamp(), worlds_fetched=NEWS_NOW.timestamp())
    for feed in ("news", "topics"):
        snapshot.entries += lodestone.parse_feed((FIXTURES / f"lodestone-{feed}.xml").read_text(encoding="utf-8"), feed)
    snapshot.entries = lodestone.dedupe(snapshot.entries)
    snapshot.worlds = lodestone.parse_worlds((FIXTURES / "lodestone-worldstatus.html").read_text(encoding="utf-8"))
    return snapshot


def lodestone_answer():
    from guide_ffxiv import lodestone
    lines, data = lodestone.report(lodestone_snapshot(), NEWS_NOW, "Cerberus")
    return True, lines, data


class FakeGuide:
    """Answers like the plugin; records every request; can be disconnected."""

    def __init__(self):
        self.sent: list[tuple[str, ...]] = []
        self.notes: dict[str, str] = {}
        self.folder = tempfile.TemporaryDirectory()
        self.bridge = Path(self.folder.name) / "pont été"
        (self.bridge / "requests").mkdir(parents=True)
        (self.bridge / "replies").mkdir()
        self.connect()
        self.delay = 0.0

    def connect(self):
        (self.bridge / "ready").write_text('{"version":"1.0.0.0","game":"2026.11.03"}', encoding="utf-8")

    def disconnect(self):
        (self.bridge / "ready").unlink(missing_ok=True)

    @property
    def online(self):
        return (self.bridge / "ready").exists()

    def patches(self, tui_module, paths_module):
        return [patch.object(tui_module, "ask_guide", self.ask), patch.object(tui_module, "plugin_online", lambda: self.online),
                patch.object(paths_module, "find_bridge", lambda: self.bridge),
                patch.object(paths_module, "config_dir", lambda: Path(self.folder.name) / "config")]

    def reply(self, ok, lines, data=None):
        return ok, lines, data

    def answer(self, args):
        key = tuple(args)
        soon = (datetime.now(timezone.utc) + timedelta(hours=2, minutes=10)).isoformat()
        week = (datetime.now(timezone.utc) + timedelta(days=3)).isoformat()
        if not self.online:
            return False, ["GuideFFXIVTerminal est indisponible (dossier cherché : test). Lance le jeu et active le plugin dans Dalamud."], None
        if key[0] == "actualites":
            return lodestone_answer()
        if key[0] == "perso":
            return True, ["Job actuel : Mage blanc niveau 100 · zone : Kozama'uka."], {
                "personnage": "Aventurière Test", "job": "Mage blanc", "niveau": 100, "zone": "Kozama'uka",
                "quetesTerminees": 1294, "quetesEnCours": 2}
        if key == ("vol",):
            return self.unpack("vol")
        if key in (("vol", "Kozama'uka"), ("vol", "ici")):
            return self.unpack("vol-kozamauka")
        if key == ("carte", "vents", "Kozama'uka"):
            return self.unpack("carte-vents")
        if key == ("nettoyage",):
            return self.unpack("nettoyage")
        if key[:2] in (("nettoyage", "garder"), ("nettoyage", "vendre"), ("nettoyage", "retirer"), ("nettoyage", "surbrillance"), ("nettoyage", "profil")):
            return True, ["Minerai de cuivre : toujours gardé.", "Relance `nettoyage` pour la simulation."], None
        if key == ("evenements",):
            return self.unpack("evenements")
        if key == ("equipement",):
            return self.unpack("equipement")
        if key in (("autour", "ici"), ("autour", "Kozama'uka")):
            return self.unpack("autour-kozamauka")
        if key in (("mission", "Sastasha"), ("mission", "4")):
            return self.unpack("mission-sastasha")
        if key == ("carte", "efface"):
            return True, ["Marqueur retiré de la carte."], {"titre": None, "efface": True, "places": 0, "points": [], "ailleurs": []}
        if key == ("zone", "Forêt centrale"):
            return self.unpack("zone-foret-centrale")
        if key in (("quete", "66748"), ("quete", "La maison de mes rêves à Lavandière")):
            return self.unpack("quete-avec-objet")
        if key[0] == "quete" and len(key) == 2 and (FIXTURES / f"quete-{key[1]}.json").exists() and key[1] != "66748":
            return self.unpack(f"quete-{key[1]}")
        if key == ("chasse", "--liste"):
            return True, ["Chasse en cours · 1 billet(s)"], {"billets": [{"nom": "Contrat d'élite du clan", "cibles": [{
                "nom": "Diacre", "zone": "La Tempête", "tues": 0, "requis": 1, "alea": None,
                "recompenses": {"experience": 0, "gils": 0, "quantiteMonnaie": 25},
                "monnaie": {"id": 10307, "nom": "Centurio"},
                "marchands": [{"pnj": "Gadfrid", "zone": "Le Cristarium", "x": 9.0, "y": 9.8, "etherite": "Le Cristarium"}],
                "points": [{"nom": "Diacre", "zone": "La Tempête", "x": 30.5, "y": 10.5, "nature": "possible"}]}]}], "carte": None}
        if key[0] == "objet" and len(key) == 2 and (FIXTURES / f"objet-{key[1]}.json").exists():
            return self.unpack(f"objet-{key[1]}")
        if key[0] == "monnaie" and len(key) == 2 and (FIXTURES / f"monnaie-{key[1]}.json").exists():
            return self.unpack(f"monnaie-{key[1]}")
        if key[0] == "activite":
            self.notes[key[1]] = key[2] if len(key) > 2 else ""
            return True, [f"{key[1]} noté : {key[2] if len(key) > 2 else 'fiche'}."], None
        if key[0] == "quotidien":
            cactpot = "fait" if self.notes.get("mini-cactpot") == "--fait" else "à vérifier"
            return True, ["Activités quotidiennes — 2/5 faites ou en attente · remise à zéro sam. 16:00 (dans 2 h 10)."], [
                activity("roulette-1", "Mission aléatoire : gain de niveaux", "fait", "bonus quotidien obtenu", soon),
                activity("roulette-2", "Mission aléatoire : défis", "à faire", "bonus quotidien disponible", soon),
                activity("mini-cactpot", "Mini Cactpot", cactpot, "tickets non lisibles", soon, "0/3"),
                activity("servants", "Servants (tâches et ventes)", "en attente", "prochain retour 13:10"),
                activity("mentor", "Mission aléatoire : mentor", "pas encore disponible", "réservée aux mentors")]
        if key[0] == "hebdo":
            return True, ["Activités hebdomadaires — 1/2."], [activity("khloe", "Carnet de Khloé", "à faire", "carnet expiré", week),
                                                               activity("front", "JcJ hebdomadaire", "fait", "fait", week)]
        if key[0] == "reset":
            return True, ["Prochaines remises à zéro"], [{"nom": "Remise à zéro quotidienne", "utc": soon, "local": soon, "fiabilite": "calculé"},
                                                          {"nom": "Remise à zéro hebdomadaire", "utc": week, "local": week, "fiabilite": "calculé"}]
        if key[0] == "monnaies":
            return True, ["Monnaies — 3 avec un solde"], [
                {"objet": 1, "nom": "Gil", "quantite": 1919092, "plafond": 999999999},
                {"objet": 28, "nom": "Mémoquartz allagois poétique", "quantite": 2000, "plafond": 2000},
                {"objet": 25, "nom": "Sceau de compagnie gridanien", "quantite": 5719, "plafond": 50000}]
        if key[0] in {"alertes", "suivi"}:
            return True, ["Rien."], []
        if key[0] == "journal":
            return True, ["Quêtes en cours (1)"], [{"id": 66748, "nom": "La maison de mes rêves à Lavandière", "etape": 1,
                                                    "objectifs": ["Parler à Margeria"], "zone": "Forêt centrale"}]
        if key[0] == "vente":
            lines = ["À mettre en vente (3)"] + [f"  - {name} [#{ident}] ×{qty} · ≈ {gain} gils net · aucune annonce"
                                                 for name, ident, qty, gain in (("Lame", 42, 2, "12 000"), ("Hache", 43, 1, "5 000"),
                                                                                ("Minerai de cuivre", 5106, 99, "800"))]
            return True, lines, None
        if key[0] == "gils":
            return True, ["Réponse longue :"] + [f"  - Ligne {index} · détail {'x' * 80}" for index in range(400)], None
        return True, [f"{' '.join(key)} : aucune donnée de test."], None

    def unpack(self, name):
        data = fixture(name)
        return data["ok"], data["lines"], data.get("data")

    async def ask(self, args, *, private_profile=False):
        from guide_ffxiv import tui
        await asyncio.sleep(self.delay)
        args = ["perso"] if private_profile else list(args)
        self.sent.append(tuple(args))
        ok, lines, data = self.answer(args)
        extra = {"officiels": fixture("evenements")["officiels"]} if tuple(args) == ("evenements",) else {}
        # Same cleaning as the real path (tui.ask_guide).
        return tui.Reply(ok, [tui.clean(line) for line in lines], 0.01, " ".join(args), tui.clean(data), tuple(args), extra)
