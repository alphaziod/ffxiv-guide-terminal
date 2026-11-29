import asyncio
import contextlib
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import time
import unittest
from unittest.mock import AsyncMock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "terminal"))

from guide_ffxiv import cli, tui
from guide_ffxiv.commands import COMMANDS, GROUPS, VIEWS, match_commands, view_for
from guide_ffxiv.cockpit_data import document
from guide_ffxiv.cockpit import Cockpit
from guide_ffxiv.cockpit_widgets import CommandForm, ConfirmCommand
import os as _os
_os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")  # the tests read the French texts


class RegistryTest(unittest.TestCase):
    def test_cli_help_and_navigation_cover_every_command(self):
        self.assertEqual({view.argv[0] for view in VIEWS}, set(COMMANDS))
        self.assertTrue(all(view.category in GROUPS for view in VIEWS))
        self.assertEqual(len({view.key for view in VIEWS}), len(VIEWS))
        self.assertEqual(tui.plan_for("cache statut").attempts, [["cache", "statut"]])
        self.assertEqual(tui.plan_for("farm gils --solo").attempts, [["farmgils", "--solo"]])
        self.assertEqual(tui.plan_for("DIAGNOSTIC").attempts, [["diagnostic"]])
        self.assertIn("version", [view.key for view in match_commands("version")])
        for name in COMMANDS:
            with self.subTest(command=name), contextlib.redirect_stdout(io.StringIO()):
                with patch.object(sys, "argv", ["ffxiv-guide", name, "--help"]):
                    with self.assertRaises(SystemExit) as caught:
                        cli.main()
                self.assertEqual(caught.exception.code, 0)

    def test_claude_session_can_read_but_cannot_mutate_via_cli(self):
        with patch.dict(os.environ, {"FFXIV_GUIDE_ASSISTANT_READ_ONLY": "1"}), \
                patch.object(cli, "send") as send, patch.object(cli.diagnostic, "stale_warning", return_value=None):
            for command in ("chasse", "carte efface", "suivi retire 1", "cache construire",
                            "exploration --carte", "peche carte!", "activite mini-cactpot fait"):
                with self.subTest(command=command), contextlib.redirect_stdout(io.StringIO()) as result:
                    with patch.object(sys, "argv", ["ffxiv-guide", "--json", *command.split()]):
                        self.assertEqual(cli.main(), 1)
                    self.assertFalse(json.loads(result.getvalue())["ok"])
            send.assert_not_called()
            send.return_value = {"ok": True, "lines": ["Ok"]}
            with patch.object(sys, "argv", ["ffxiv-guide", "--json", "perso"]), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(cli.main(), 0)
            self.assertEqual(send.call_args.args[0]["mode"], "perso")
            self.assertNotIn("options", send.call_args.args[0])

    def test_claude_invocation_keeps_local_guide_and_no_session_persistence(self):
        from types import SimpleNamespace

        with tempfile.TemporaryDirectory() as temp, patch.object(tui, "CLAUDE_DIR", Path(temp)), \
                patch.object(tui.shutil, "which", side_effect=lambda name: name), \
                patch.object(tui, "plugin_online", return_value=True), \
                patch.object(tui.paths, "settings", return_value={}), \
                patch.object(tui.asyncio, "create_subprocess_exec", new_callable=AsyncMock) as launch:
            launch.return_value = SimpleNamespace(returncode=0, communicate=AsyncMock(return_value=(b"Une reponse.", b"")))
            reply = asyncio.run(tui.ask_claude("Une question de test ?"))
            self.assertTrue(reply.ok)
            self.assertEqual(reply.command, "avec le guide")
            self.assertIn("--no-session-persistence", launch.call_args.args)
            self.assertIn("Bash(ffxiv-guide --json:*)", launch.call_args.args)
            self.assertEqual(launch.call_args.kwargs["env"]["FFXIV_GUIDE_ASSISTANT_READ_ONLY"], "1")

    def test_skill_and_apostrophes_preserve_exact_names(self):
        self.assertEqual(tui.plan_for("quete L'appel du \u00ab h\u00e9ros \u00bb").attempts,
                         [["quete", "L'appel", "du", "\u00ab", "h\u00e9ros", "\u00bb"]])
        self.assertEqual(tui.plan_for('objet "L\'appel du guerrier"').attempts,
                         [["objet", "L'appel du guerrier"]])
        with self.assertRaises(ValueError):
            view_for(["carte", "quete"]).build("")
        self.assertEqual(view_for(["carte", "quete"]).build("L'appel"), ["carte", "quete", "L'appel"])


class PresentationTest(unittest.TestCase):
    def test_legacy_sale_and_quest_actions_keep_ids_and_coordinates(self):
        sale = tui.Reply(True, ["Vente", "  - Lame [#42] ×2 · ≈ 12 000 gils net · aucune annonce"], 1, "vente", argv=("vente",))
        table = document(sale).sections[0]
        self.assertEqual(table.rows[0].open, ("objet", "42"))
        self.assertIn(12000, table.rows[0].cells)
        zone = tui.Reply(True, ["Forêt", "  - [bleue · accessible] L'appel [#65542] · niv. 10",
                                "    Départ : PNJ, Forêt (X 8.8 · Y 9.8)."], 1, "zone", argv=("zone",))
        quest = document(zone).sections[0].rows[0]
        self.assertEqual(quest.open, ("quete", "65542"))
        self.assertEqual(quest.marker, ("carte", "quete", "65542"))
        self.assertIn("X 8.8 · Y 9.8", " ".join(quest.details))

    def test_quest_items_cannot_turn_into_quest_markers(self):
        reply = tui.Reply(True, [
            "L'appel [#65542] — en cours (séquence 1)",
            "  Objets répertoriés sur l’ensemble de la quête (Allagan Tools) :",
            "    - Lingot [#42] ×2 · inventaire 1",
            "  Objets demandés au cours de la quête : Vis [#43] · possédé 0 · Planche [#44] · possédé 5.",
        ], 0.1, argv=("quete", "65542"))
        rows = [row for section in document(reply).sections for row in section.rows]
        self.assertEqual([row.open for row in rows], [("quete", "65542"), ("objet", "42"), ("objet", "43"), ("objet", "44")])

    def test_structured_fishing_and_vista_use_existing_map_commands(self):
        fish = tui.Reply(True, ["Pêche"], 0.1, data={"resultats": [
            {"id": 20001, "objet": 37, "nom": "Lotte", "points": [{"coordonnees": "X 3.2 · Y 7.9"}]},
        ]}, argv=("peche", "Lotte"))
        row = document(fish).sections[0].rows[0]
        self.assertEqual(row.open, ("objet", "37"))
        self.assertEqual(row.marker, ("peche", "Lotte", "--carte"))
        vista = tui.Reply(True, ["Panoramas"], 0.1, data={"panoramas": [
            {"id": 25, "nom": "Les Cascades", "zone": "Forêt", "observe": False, "position": "X 6.6 · Y 12.3"},
        ]}, argv=("exploration", "Forêt"))
        row = document(vista).sections[0].rows[0]
        self.assertFalse(row.open)
        self.assertEqual(row.marker, ("exploration", "Forêt", "--carte"))

    def test_structured_currency_amount_and_empty_collection(self):
        currencies = tui.Reply(True, ["Monnaies"], 0.1, data=[{"nom": "Sceaux", "objet": 20, "quantite": 2000, "plafond": 50000}], argv=("monnaies",))
        table = document(currencies).sections[0]
        self.assertIn(2000, table.rows[0].cells)
        self.assertEqual(table.rows[0].open, ("objet", "20"))
        self.assertFalse(document(tui.Reply(True, ["Aucun"], 0, data=[], argv=("alertes",))).sections)


class CockpitInteractionTest(unittest.IsolatedAsyncioTestCase):
    """End to end through the real ffxiv-guide CLI and bridge files (a fake plugin answers the files)."""

    async def asyncSetUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        path = Path(tmp.name)
        self.bridge = path / "pont été"
        self.bridge.mkdir()
        (self.bridge / "requests").mkdir()
        (self.bridge / "replies").mkdir()
        (self.bridge / "ready").write_text('{"version":"1.0.0.0"}')
        self.config = path / "settings"
        env = patch.dict(os.environ, {"FFXIV_GUIDE_DIR": str(self.bridge), "XDG_CONFIG_HOME": str(self.config)})
        env.start()
        self.addCleanup(env.stop)
        config = patch("guide_ffxiv.paths.config_dir", return_value=self.config)
        config.start()
        self.addCleanup(config.stop)
        self.sent = []
        self.cache_status_reads = 0
        self.task = asyncio.create_task(self.answer_requests())
        self.addAsyncCleanup(self.stop_bridge)

    async def stop_bridge(self):
        self.task.cancel()
        with contextlib.suppress(asyncio.CancelledError):
            await self.task

    async def answer_requests(self):
        served = set()
        while True:
            for request in (self.bridge / "requests").glob("*.json"):
                if request.name in served:
                    continue
                try:
                    args = json.loads(request.read_text(encoding="utf-8"))
                except FileNotFoundError:
                    continue
                served.add(request.name)
                self.sent.append(args)
                mode = args["mode"]
                data = None
                if mode == "perso":
                    data = {"personnage": "Aventurière Test", "job": "Mage blanc", "niveau": 100, "zone": "Forêt",
                            "quetesTerminees": 24, "quetesEnCours": 2}
                    lines = ["Job actuel : Mage blanc niveau 100 · zone : Forêt."]
                elif mode == "vente":
                    lines = ["À vendre",
                             "  - Lame [#42] ×2 · ≈ 12 000 gils net · aucune annonce",
                             "  - Hache [#43] ×1 · ≈ 5 000 gils net · aucune annonce"]
                elif mode == "zone":
                    lines = ["Forêt", "  - [bleue · accessible] L'appel [#65542] · niv. 10",
                             "    Départ : PNJ, Forêt (X 8.8 · Y 9.8)."]
                elif mode == "objet":
                    lines = ["Lame [#42]", "Inventaire du personnage : 2."]
                elif mode == "carte":
                    lines = ["Carte : test · 1 point(s) marqué(s).", "  - L'appel — Forêt (X 8.8 · Y 9.8)"]
                elif mode == "cache":
                    self.cache_status_reads += 1
                    data = {"job": {"enCours": self.cache_status_reads == 1, "fait": self.cache_status_reads, "total": 2}}
                    lines = ["Construction terminée" if self.cache_status_reads > 1 else "Cache : en cours."]
                else:
                    data = []
                    lines = ["Aucune entrée."]
                answer = self.bridge / "answer.tmp"
                answer.write_text(json.dumps({"ok": True, "lines": lines, "data": data}), encoding="utf-8")
                answer.replace(self.bridge / "replies" / request.name)
            await asyncio.sleep(0.01)

    async def until(self, pilot, condition, timeout=15.0, app=None):
        # Time-based: the cockpit starts the real CLI in a subprocess, which a cold CI runner can take
        # several seconds to import. A passing condition still returns at once.
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if condition():
                return
            await pilot.pause(0.05)
        self.assertTrue(condition(), "L’état attendu n’est pas apparu dans le cockpit.\n" + self.diagnosis(app))

    def diagnosis(self, app=None):
        """What the fake plugin and the cockpit saw, so a CI-only failure says where it stopped."""
        lines = [f"requêtes servies : {[m.get('mode') for m in self.sent]}",
                 f"faux plugin actif : {not self.task.done()}"
                 + (f" (exception : {self.task.exception()!r})" if self.task.done() and not self.task.cancelled() else ""),
                 f"requests/ : {sorted(p.name for p in (self.bridge / 'requests').iterdir())}",
                 f"replies/ : {sorted(p.name for p in (self.bridge / 'replies').iterdir())}"]
        if app is not None:
            profile = getattr(app, "profile", None)
            lines.append(f"cockpit : link={getattr(app, 'link', None)!r} profile_loading={getattr(app, 'profile_loading', None)} "
                         f"profile={None if profile is None else (profile.ok, profile.lines[:2])}")
        return "\n".join(lines)

    async def test_real_cli_bridge_search_table_drawer_marker_and_history(self):
        app = Cockpit()
        async with app.run_test(size=(118, 31)) as pilot:
            await self.until(pilot, lambda: app.profile is not None and app.profile.ok, app=app)
            self.assertTrue(any(msg.get("options") == {"identite": "true"} for msg in self.sent))
            self.assertIn("Aventurière Test", str(app.find("status").render()))
            await pilot.press("ctrl+k")
            await pilot.press(*"version")
            await pilot.pause(.3)
            self.assertEqual(type(app.screen).__name__, "CommandPalette")
            await pilot.press("enter")
            if type(app.screen).__name__ == "CommandPalette":
                await pilot.press("enter")
            await self.until(pilot, lambda: app.page.argv == ("version",) and not app.page.loading)

            app.handle_input("vente")
            await self.until(pilot, lambda: not app.page.loading and len(app.rows) == 2)
            app.set_sort(0)
            self.assertEqual(app.rows[0].title, "Hache")
            await pilot.press("ctrl+f", "l", "a", "m", "e")
            await pilot.pause(.1)
            self.assertEqual([row.title for row in app.rows], ["Lame"])
            app.query_one("#rows").focus()
            await pilot.press("enter")
            await pilot.press("enter")                                 # first drawer action: the item fiche
            await self.until(pilot, lambda: app.page.argv == ("objet", "42") and not app.page.loading)
            self.assertTrue(any(msg["mode"] == "objet" and msg["query"] == "42" for msg in self.sent))
            await pilot.press("ctrl+d")
            self.assertIn(("objet", "42"), app.favorites)

            app.handle_input("zone ici")
            await self.until(pilot, lambda: not app.page.loading and app.page.argv == ("zone", "ici"))
            app.query_one("#rows").focus()
            await pilot.press("enter")
            actions = app.query_one("#drawer-actions")
            labels = [str(actions.get_option_at_index(i).prompt) for i in range(actions.option_count)]
            marker = next(i for i, label in enumerate(labels) if "Marquer" in label)
            actions.focus()                                            # Tab from the table reaches the other actions
            actions.highlighted = marker
            await pilot.press("enter")                                 # explicit button: no confirmation dialog
            await self.until(pilot, lambda: not app.page.loading and app.page.argv[:2] == ("carte", "quete"))
            self.assertTrue(any(msg.get("cible") == "quete" and msg["query"] == "65542" for msg in self.sent))
            self.assertIn("1 point(s) marqué(s)", app.pres.summary.plain)
            await pilot.press("ctrl+h")
            self.assertEqual(app.page.library, "history")
            self.assertTrue(app.query_one("#library").option_count >= 3)
            await pilot.press("ctrl+l")
            self.assertEqual(app.query_one("#library").option_count, 1)

    async def test_narrow_rail_form_cache_progress_and_disconnection(self):
        app = Cockpit()
        async with app.run_test(size=(60, 20)) as pilot:
            await self.until(pilot, lambda: app.profile is not None, app=app)
            self.assertTrue(app.screen.has_class("tiny"))
            self.assertFalse(app.query_one("#rail").display)
            self.assertLessEqual(app.query_one("#prompt").region.bottom, 20)
            self.assertLessEqual(app.query_one("#clear-markers").region.right, 60)
            await pilot.press("ctrl+b")
            self.assertTrue(app.query_one("#rail").display and app.query_one("#rail").has_focus)
            await pilot.press("ctrl+b")
            app.open_view_key("quete")
            self.assertIsInstance(app.screen, CommandForm)
            await pilot.pause()
            self.assertEqual(app.focused.id, "argument")
            await pilot.click("#run-form")
            self.assertIn("Renseigne", str(app.screen.query_one("#form-error").render()))
            await pilot.press("escape")
            self.assertNotIsInstance(app.screen, CommandForm)

            app.handle_input("cache statut")                           # a running job is re-read until it ends
            await self.until(pilot, lambda: self.cache_status_reads >= 2 and not app.page.loading and
                             app.page.replies[0].lines[0] == "Construction terminée")

            app.handle_input("vente")
            await self.until(pilot, lambda: not app.page.loading and app.page.argv == ("vente",))
            (self.bridge / "ready").unlink()
            app.update_connection()
            app.handle_input("vente")
            self.assertTrue(app.page.cached)
            self.assertIn("copie de session", str(app.find("meta").render()))
            self.assertEqual(len([msg for msg in self.sent if msg["mode"] == "vente"]), 1)


if __name__ == "__main__":
    unittest.main()
