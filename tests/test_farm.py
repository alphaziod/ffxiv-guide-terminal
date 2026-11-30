import os
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "terminal"))
os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")

from guide_ffxiv import cli, tui, views
from guide_ffxiv.commands import COMMANDS, SPACE_BY_KEY, needs_confirmation, sensitive


class FarmCommandTest(unittest.TestCase):
    def test_farm_words_go_to_the_donjon_command_but_farm_gils_and_bare_farm_stay(self):
        self.assertIn("farmdonjon", COMMANDS)
        self.assertIn("farmdonjon", SPACE_BY_KEY["farm"].tabs)   # espace Farm dédié : démarrer / en cours
        self.assertIn("farmgils", SPACE_BY_KEY["farm"].tabs)
        message, _json = cli.module_request(["farm", "doma"])
        self.assertEqual((message["mode"], message["query"]), ("farmdonjon", "doma"))
        message, _json = cli.module_request(["--json", "farm", "stop"])
        self.assertEqual((message["mode"], message["query"]), ("farmdonjon", "stop"))
        message, _json = cli.module_request(["farm", "gils", "--solo"])
        self.assertEqual(message["mode"], "farmgils")
        self.assertEqual(tui.plan_for("farm doma").attempts, [["farmdonjon", "doma"]])
        self.assertEqual(tui.plan_for("farm gils --solo").attempts, [["farmgils", "--solo"]])
        self.assertEqual(tui.plan_for("farm").attempts, [["farm"]])

    def test_starting_is_refused_to_the_read_only_assistant_but_state_is_allowed(self):
        self.assertFalse(cli.assistant_read_only({"mode": "farmdonjon", "query": "doma"}))
        self.assertFalse(cli.assistant_read_only({"mode": "farmdonjon", "query": "stop"}))
        self.assertTrue(cli.assistant_read_only({"mode": "farmdonjon", "query": ""}))
        self.assertTrue(cli.assistant_read_only({"mode": "farmdonjon", "query": "etat"}))
        self.assertTrue(sensitive(["farmdonjon", "doma"]))
        self.assertEqual(needs_confirmation(["farmdonjon", "stop"]), "")


class FarmViewTest(unittest.TestCase):
    def test_active_farm_lists_items_and_offers_a_stop_button(self):
        data = {"actif": True, "donjon": {"id": 1, "nom": "Château de Doma"}, "totaux": {"objets": 3, "sceaux": 420, "objetsPnj": 1, "gilsPnj": 50},
                "objets": [{"id": 10, "nom": "Casque", "hq": False, "quantite": 2, "sceaux": 420, "gilsPnj": 20, "cible": "sceaux"},
                           {"id": 11, "nom": "Bague", "hq": False, "quantite": 1, "sceaux": 0, "gilsPnj": 50, "cible": "vendre"}]}
        reply = tui.Reply(True, ["Farm en cours", "Obtenu", "  - Casque"], 0.1, data=data, argv=("farmdonjon",))
        presentation = views.present(("farmdonjon",), [reply])
        self.assertEqual(presentation.kind, "table")
        self.assertEqual(len(presentation.tables[0].rows), 2)
        self.assertEqual(presentation.buttons, [("Arrêter le farm", ("farmdonjon", "stop"), "note")])
        self.assertIn("420", presentation.summary.plain)

    def test_gil_plan_shows_the_gils_earned(self):
        data = {"actif": True, "compteur": "gils", "donjon": {"nom": "Essai"}, "gils": {"gagnes": 1250}, "totaux": {"objets": 1, "valeur": 400}, "objets": []}
        reply = tui.Reply(True, ["Farm en cours"], 0.1, data=data, argv=("farmdonjon",))
        self.assertIn("+1 250", views.present(("farmdonjon",), [reply]).summary.plain)

    def test_no_farm_falls_back_to_the_plain_text(self):
        reply = tui.Reply(True, ["Aucun farm en cours."], 0.1, data={"actif": False}, argv=("farmdonjon",))
        self.assertEqual(views.present(("farmdonjon",), [reply]).buttons, [])


if __name__ == "__main__":
    unittest.main()


class FarmMenuViewTest(unittest.TestCase):
    """Sans farm en cours, la page Farm liste les farms avec « Démarrer ce farm » ; farmgils devient un tableau cliquable."""

    def test_menu_and_farmgils_rows_start_a_farm(self):
        from types import SimpleNamespace
        from guide_ffxiv import views
        menu = SimpleNamespace(ok=True, data={"actif": False, "plans": [
            {"id": "doma", "nom": "Château de Doma", "compteur": "sceaux", "etapes": ["Étape 1"]},
            {"id": "alea", "nom": "ALÉA", "compteur": "gils", "etapes": []}]}, lines=["Aucun farm en cours."], command="farmdonjon")
        page = views.farm_menu(menu)
        rows = page.tables[0].rows
        self.assertEqual(len(rows), 2)
        self.assertIn(("farmdonjon", "doma"), [action[1] for action in rows[0].actions])
        gils = SimpleNamespace(ok=True, data={"sansMetier": {"rentable": {"nom": "ALÉA", "gilsParHeure": 0, "effort": 3, "activer": "alea", "etapes": ["a", "b", "c"]}},
                                              "avecMetier": [{"metier": "Forgeron", "niveau": 90, "methodes": {
                                                  "rentable": {"nom": "Lingot", "gilsParHeure": 120000, "effort": 4, "activer": "craft-5057", "etapes": []}}}]},
                               lines=[], command="farmgils")
        table = views.farm_gils(gils).tables[0]
        self.assertEqual([r.actions[0][1] for r in table.rows], [("farmdonjon", "alea"), ("farmdonjon", "craft-5057")])
