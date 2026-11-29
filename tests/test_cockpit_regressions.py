"""Regression tests for crashes and parsing errors seen in the ff14 cockpit (P0)."""

import asyncio
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "terminal"))

from guide_ffxiv import tui
from guide_ffxiv.cockpit_data import document, split_outside
import os as _os
_os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")  # the tests read the French texts

# Exactly how the plugin words a `carte vents` answer.
MAP_LINES = [
    "Carte : Vents éthérés — Kozama'uka · 3 point(s) marqué(s). Le marqueur précédent est remplacé.",
    "  - Quête de vol Le rite de passage des vents — Kozama'uka (X 16.5 · Y 10.4)",
    "  - Vent du terrain — Kozama'uka (X 20.1 · Y 30.2)",
    "  - Vent du terrain — Kozama'uka (X 5.0 · Y 7.7)",
]


def map_reply(argv=("carte", "vents", "Kozama'uka")):
    return tui.Reply(True, MAP_LINES, 0.01, " ".join(argv), None, tuple(argv))


class ParsingTest(unittest.TestCase):
    def test_split_keeps_coordinates_whole(self):
        self.assertEqual(split_outside("A (X 1.0 · Y 2.0) · B"), ["A (X 1.0 · Y 2.0)", "B"])
        self.assertEqual(split_outside("a · b · c", limit=1), ["a", "b · c"])

    def test_each_marked_point_is_its_own_row_with_both_coordinates(self):
        doc = document(map_reply())
        self.assertEqual(len(doc.sections), 1)
        rows = doc.sections[0].rows
        self.assertEqual([row.cells for row in rows], [
            ("Quête de vol Le rite de passage des vents", "Kozama'uka", "X 16.5 · Y 10.4"),
            ("Vent du terrain", "Kozama'uka", "X 20.1 · Y 30.2"),
            ("Vent du terrain", "Kozama'uka", "X 5.0 · Y 7.7"),
        ])
        # The announced count matches the rows really shown.
        self.assertIn("3 point(s)", doc.summary)

    def test_structured_points_win_over_text(self):
        reply = tui.Reply(True, ["Carte : test · 1 point(s) marqué(s)."], 0, "carte objet 5", {
            "points": [{"nom": "Filon", "zone": "Forêt centrale", "x": 12.3, "y": 4.5}],
        }, ("carte", "objet", "5"))
        self.assertEqual(document(reply).sections[0].rows[0].cells, ("Filon", "Forêt centrale", "X 12.3 · Y 4.5"))

    def test_indented_bullets_are_not_merged_into_the_previous_entry(self):
        reply = tui.Reply(True, ["Résultats :", "- Premier · 1 gil", "  - Second · 2 gils", "  - Troisième · 3 gils"], 0,
                          "gils", None, ("gils",))
        rows = document(reply).sections[0].rows
        self.assertEqual([row.cells[0] for row in rows], ["Premier", "Second", "Troisième"])


class LifecycleTest(unittest.IsolatedAsyncioTestCase):
    """Rapid selections used to mount a second #details-title before the first one was removed."""

    async def asyncSetUp(self):
        from guide_ffxiv.cockpit import Cockpit

        async def fake(args, private_profile=False):
            await asyncio.sleep(0)
            if private_profile or args[0] == "perso":
                return tui.Reply(True, ["Job actuel : Mage blanc niveau 100 · zone : Kozama'uka."], 0.01, "perso",
                                 {"personnage": "Test"}, ("perso",))
            if args[0] == "carte":
                return map_reply(tuple(args))
            if args[0] == "objet":
                return tui.Reply(True, [f"Objet [#{args[1]}]", "Inventaire du personnage : 1."], 0.01, " ".join(args), None, tuple(args))
            return tui.Reply(True, ["Résultats :", "- Lame [#42] ×2 · ≈ 12 000 gils net", "- Hache [#43] ×1 · ≈ 5 000 gils net"],
                             0.01, " ".join(args), None, tuple(args))

        for target, value in ((tui, "ask_guide"), (tui, "plugin_online")):
            patcher = patch.object(target, value, fake if value == "ask_guide" else (lambda: True))
            patcher.start()
            self.addCleanup(patcher.stop)
        self.app_class = Cockpit

    async def wait(self, pilot, condition, message):
        for _ in range(60):
            if condition():
                return
            await pilot.pause(0.03)
        self.fail(message)

    async def test_repeated_clicks_and_fast_selection_changes_do_not_crash(self):
        app = self.app_class()
        async with app.run_test(size=(120, 35)) as pilot:
            app.open_command(("carte", "vents", "Kozama'uka"))
            await self.wait(pilot, lambda: not app.page.loading and len(app.rows) == 3, "les 3 points s’affichent")
            table = app.query_one("#rows")
            for index in range(30):
                table.focus()
                table.move_cursor(row=index % 3)
                await pilot.press("enter")                 # opens the drawer on this row
                if index % 4 == 0:
                    await pilot.press("escape")            # closes it
                    app.action_drawer()                    # reopens it at once
                if index % 7 == 0:
                    await pilot.click(table, offset=(3, 1 + index % 3))
            await pilot.pause(0.3)
            self.assertTrue(app.is_running)
            self.assertEqual(len(app.query("#drawer-title")), 1)
            self.assertEqual(str(app.query_one("#drawer-title").render()), app.rows[app.page.detail].title)

    async def test_concurrent_refreshes_and_back_and_forth_between_fiches(self):
        app = self.app_class()
        async with app.run_test(size=(100, 30)) as pilot:
            for round_ in range(4):
                app.open_command(("vente",))
                app.action_refresh()
                await self.wait(pilot, lambda: not app.page.loading and len(app.rows) == 2, "la vente s’affiche")
                app.open_command(("objet", str(42 + round_ % 2)))
                await self.wait(pilot, lambda: not app.page.loading, "la fiche objet s’affiche")
                app.action_back()
                await pilot.pause(0.05)
                self.assertEqual(app.page.argv, ("vente",))
            app.query_one("#rows").focus()
            for _ in range(10):
                app.action_drawer()
            app.action_clear_markers()
            app.action_clear_markers()
            await pilot.pause(0.3)
            self.assertTrue(app.is_running)
            self.assertEqual(len(app.query("#drawer-title")), 1)


if __name__ == "__main__":
    unittest.main()
