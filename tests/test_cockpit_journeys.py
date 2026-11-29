"""Player journeys through the ff14 cockpit, driven like a real session (keyboard and mouse),
on real reply shapes captured from the game data (tests/fixtures)."""

import tempfile
import time
from pathlib import Path
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "terminal"))
sys.path.insert(0, str(Path(__file__).resolve().parent))

from cockpit_fake import FakeGuide
from guide_ffxiv import paths, tui
from guide_ffxiv.cockpit import Cockpit
from textual.widgets import OptionList, Select
import os as _os
_os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")  # the tests read the French texts


class Journey(unittest.IsolatedAsyncioTestCase):
    size = (130, 38)

    async def asyncSetUp(self):
        self.guide = FakeGuide()
        for patcher in self.guide.patches(tui, paths):
            patcher.start()
            self.addCleanup(patcher.stop)
        self.addCleanup(self.guide.folder.cleanup)

    async def wait(self, pilot, condition, message="état attendu absent", timeout=15.0):
        # Time-based, like test_cockpit.until: slow CI runners need more than a fixed number of tries.
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if condition():
                return
            await pilot.pause(0.03)
        self.fail(message)

    async def loaded(self, pilot, app, argv=None):
        await self.wait(pilot, lambda: not app.page.loading and (argv is None or app.page.argv == tuple(argv)),
                        f"la page {argv} ne s’est pas chargée (page actuelle : {app.page.argv})")

    @staticmethod
    def option_texts(app, widget_id):
        widget = app.query_one(f"#{widget_id}", OptionList)
        return [str(widget.get_option_at_index(index).prompt) for index in range(widget.option_count)]

    async def choose(self, pilot, app, widget_id, label):
        texts = self.option_texts(app, widget_id)
        index = next((i for i, text in enumerate(texts) if label in text), None)
        self.assertIsNotNone(index, f"« {label} » absent de #{widget_id} : {texts}")
        widget = app.query_one(f"#{widget_id}", OptionList)
        widget.focus()
        widget.highlighted = index
        await pilot.press("enter")


class FlightJourney(Journey):
    async def test_unlock_flight_dawntrail_zone_markers_refresh_and_global_clear(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.open_space("quetes")
            await self.loaded(pilot, app, ("autour", "ici"))       # the space opens on « Autour de moi »
            await pilot.click(next(tab for tab in app.query(".tab") if tab.name == "vol"))
            await self.loaded(pilot, app, ("vol",))
            self.assertEqual(app.space_for(app.page), "quetes")
            # Sections by expansion, opening on the first one with zones left.
            picker = app.query_one("#section", Select)
            self.assertTrue(picker.display)
            dawntrail = next(table for table in app.pres.tables if table.key.startswith("dawntrail"))
            picker.value = dawntrail.key
            await pilot.pause(0.1)
            self.assertEqual(app.page.section, dawntrail.key)
            zone = next(index for index, row in enumerate(app.rows) if row.title == "Kozama'uka")
            table = app.query_one("#rows")
            table.focus()
            table.move_cursor(row=zone)
            await pilot.press("enter")                                  # opens the drawer
            self.assertEqual(app.page.detail, zone)
            await self.choose(pilot, app, "drawer-actions", "Vents et quêtes de vol de la zone")
            await self.loaded(pilot, app, ("vol", "Kozama'uka"))
            self.assertIn("0/", app.pres.summary.plain)
            missing = [row for row in app.rows if row.cells[0].plain == "●"]
            self.assertTrue(missing and all(row.cells[3].startswith("X ") and "· Y " in row.cells[3] for row in missing))
            table.focus()
            table.move_cursor(row=0)
            await pilot.press("enter")
            await self.choose(pilot, app, "drawer-actions", "Marquer tous les vents manquants")
            await self.loaded(pilot, app, ("carte", "vents", "Kozama'uka"))
            # Every announced point is listed once, with its full name and both coordinates.
            self.assertIn("12 point(s) marqué(s) sur la carte du jeu · confirmé par le plugin", app.pres.summary.plain)
            self.assertEqual(len(app.rows), 12)
            self.assertTrue(all(row.cells[2].startswith("X ") for row in app.rows))
            sent_before = len(self.guide.sent)
            await pilot.press("f5")                                     # refresh = same request again
            await self.loaded(pilot, app, ("carte", "vents", "Kozama'uka"))
            self.assertEqual(self.guide.sent[sent_before], ("carte", "vents", "Kozama'uka"))
            page = app.page
            await pilot.click("#clear-markers")                         # global button, any page
            await self.wait(pilot, lambda: ("carte", "efface") in self.guide.sent and not app.clearing_markers)
            self.assertIs(app.page, page, "effacer les marqueurs ne change pas de page")
            # Back returns to the zone, then to the flight overview on Dawntrail, cursor on Kozama'uka.
            await pilot.press("alt+left")
            self.assertEqual(app.page.argv, ("vol", "Kozama'uka"))
            await pilot.press("alt+left")
            self.assertEqual((app.page.argv, app.page.section), (("vol",), dawntrail.key))
            self.assertEqual(app.rows[app.query_one("#rows").cursor_row].title, "Kozama'uka")
            await pilot.press("alt+right")
            self.assertEqual(app.page.argv, ("vol", "Kozama'uka"))

    async def test_marker_clear_shortcut_and_disconnected_plugin(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            await pilot.press(app.marker_binding)
            await self.wait(pilot, lambda: ("carte", "efface") in self.guide.sent and not app.clearing_markers)
            self.guide.disconnect()
            app.update_connection()
            count = len(self.guide.sent)
            await pilot.click("#clear-markers")
            await self.wait(pilot, lambda: not app.clearing_markers)
            self.assertEqual(len(self.guide.sent), count, "hors ligne, aucune requête n’est envoyée")
            self.assertTrue(any("Plugin déconnecté" in str(note.message) for note in app._notifications))
            # Double click never sends two clears at once.
            self.guide.connect()
            app.update_connection()
            self.guide.delay = 0.2
            count = len(self.guide.sent)
            app.action_clear_markers()
            app.action_clear_markers()
            await self.wait(pilot, lambda: not app.clearing_markers)
            self.assertEqual(sum(1 for args in self.guide.sent[count:] if args == ("carte", "efface")), 1)


class QuestItemJourney(Journey):
    async def test_quest_prerequisite_item_source_and_back_keeps_position(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.handle_input("quete 66748")
            await self.loaded(pilot, app, ("quete", "66748"))
            links = self.option_texts(app, "fiche-links")
            self.assertTrue(any("Prérequis : Bienvenue à Gridania · terminée" in text for text in links), links)
            self.assertTrue(any("Départ : Margeria — Forêt centrale (X 21.7 · Y 21.9)" in text for text in links), links)
            await self.choose(pilot, app, "fiche-links", "Objet demandé : Minerai de cuivre")
            await self.loaded(pilot, app, ("objet", "5106"))
            self.assertEqual(app.space_for(app.page), "accueil")
            item_links = self.option_texts(app, "fiche-links")
            self.assertTrue(any("Vendeur : O'rhoyod — Vieille Gridania (X 14.4 · Y 8.9)" in text for text in item_links), item_links)
            self.assertTrue(any("Prix par monde" in text for text in item_links))
            await pilot.press("alt+left")
            self.assertEqual(app.page.argv, ("quete", "66748"))
            self.assertTrue(any("Objet demandé" in text for text in self.option_texts(app, "fiche-links")))
            self.assertEqual(sum(1 for args in self.guide.sent if args == ("quete", "66748")), 1, "le retour ne relance pas la quête")


class EconomyJourney(Journey):
    async def test_sort_filter_open_item_and_return_with_filters(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.open_space("economie")
            await self.loaded(pilot, app, ("vente",))
            self.assertEqual(len(app.rows), 3)
            table = app.query_one("#rows")
            await self.wait(pilot, lambda: table.row_count == 3 and table.region.height > 3, "le tableau est dessiné")
            await pilot.pause(0.1)
            await pilot.click(table, offset=(4, 0))                    # header of the first column
            await self.wait(pilot, lambda: app.page.sort_column == 0, "le clic sur l’en-tête trie")
            self.assertEqual(app.rows[0].title, "Hache")
            await pilot.press("ctrl+f", "m", "i", "n")
            await self.wait(pilot, lambda: [row.title for row in app.rows] == ["Minerai de cuivre"], "le filtre s’applique")
            table = app.query_one("#rows")
            table.focus()
            await pilot.press("enter")
            await self.choose(pilot, app, "drawer-actions", "Ouvrir : Fiche objet")
            await self.loaded(pilot, app, ("objet", "5106"))
            await pilot.press("alt+left")
            self.assertEqual((app.page.argv, app.page.filter_text, app.page.sort_column), (("vente",), "min", 0))
            self.assertEqual([row.title for row in app.rows], ["Minerai de cuivre"])
            self.assertEqual(app.query_one("#filter").value, "min")


class ActivityJourney(Journey):
    async def test_checklist_deadlines_details_manual_note_and_refresh(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.open_space("activites")
            await self.loaded(pilot, app, ("quotidien",))
            titles = [row.title for row in app.rows]
            self.assertEqual(titles[0], "Mission aléatoire : défis", "ce qui reste à faire vient d’abord")
            self.assertEqual(titles[-1], "Mission aléatoire : mentor", "ce qui est verrouillé vient en dernier")
            deadline = app.rows[0].cells[4]
            self.assertRegex(deadline, r"^dans 2 h (0[0-9]|10)$")
            self.assertIn("faites ou en attente", app.pres.summary.plain)
            cactpot = titles.index("Mini Cactpot")
            table = app.query_one("#rows")
            table.focus()
            table.move_cursor(row=cactpot)
            await pilot.press("enter")
            self.assertIn("Comment : Guichet du Gold Saucer.", " ".join(app.rows[cactpot].details))
            await self.choose(pilot, app, "drawer-actions", "Noter faite")
            await self.wait(pilot, lambda: ("activite", "mini-cactpot", "--fait") in self.guide.sent)
            await self.wait(pilot, lambda: not app.page.loading and any(
                row.title == "Mini Cactpot" and row.cells[0].plain == "✓" for row in app.rows), "la note est relue")
            self.assertEqual(app.page.argv, ("quotidien",), "noter une activité ne quitte pas la liste")


class RobustnessJourney(Journey):
    async def test_long_answer_resize_history_disconnect_error_empty_and_reconnect(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.handle_input("vente")
            await self.loaded(pilot, app, ("vente",))
            # Very long answer: one fiche, scrollable, nothing lost.
            app.handle_input("gils")
            await self.loaded(pilot, app, ("gils",))
            self.assertEqual(len(app.page.replies[0].lines), 401)
            if app.pres.kind == "table":
                self.assertEqual(len(app.rows), 400)
            else:
                scroll = app.query_one("#fiche-scroll")
                scroll.scroll_end(animate=False)
                await pilot.pause(0.05)
                self.assertGreater(scroll.scroll_y, 100)
            for width, height in ((60, 20), (90, 30), (160, 45), (42, 16)):
                await pilot.resize_terminal(width, height)
                await pilot.pause(0.2)
                self.assertTrue(app.query_one("#clear-markers").region.right <= width, "le bouton marqueurs reste visible")
                self.assertTrue(app.query_one("#prompt").region.bottom <= height)
            await pilot.resize_terminal(*self.size)
            # History page lists visited pages and reopens them without a new request.
            await pilot.press("ctrl+h")
            self.assertEqual(app.page.library, "history")
            await self.choose(pilot, app, "library", "À vendre")
            self.assertEqual(app.page.argv, ("vente",))
            # Disconnection: the cockpit keeps working with session copies, says so, sends nothing.
            self.guide.disconnect()
            app.update_connection()
            sent = len(self.guide.sent)
            app.handle_input("vente")
            await self.loaded(pilot, app, ("vente",))
            self.assertTrue(app.page.cached)
            self.assertIn("copie de session", str(app.query_one("#meta").render()))
            self.assertEqual(len(self.guide.sent), sent)
            app.handle_input("hebdo")                                      # never read: honest error
            await self.loaded(pilot, app, ("hebdo",))
            self.assertFalse(app.page.replies[0].ok)
            self.assertIn("indisponible", " ".join(app.page.replies[0].lines))
            # Unknown command words go to the intents / Claude, never crash.
            app.use_claude = False
            app.handle_input("zzqx ?")
            await self.wait(pilot, lambda: not app.page.loading)
            # Empty result and reconnection.
            self.guide.connect()
            app.update_connection()
            app.handle_input("alertes")
            await self.loaded(pilot, app, ("alertes",))
            self.assertTrue(app.page.replies[0].ok)
            self.assertTrue(app.is_running)

    async def test_keyboard_only_and_mouse_only(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            # Keyboard: rail → space → tab shortcut → drawer → escape → back.
            await pilot.press("ctrl+b")
            rail = app.query_one("#rail", OptionList)
            self.assertTrue(rail.has_focus)
            rail.highlighted = 1
            await pilot.press("enter")
            await self.loaded(pilot, app, ("quotidien",))
            await pilot.press("alt+2")
            await self.loaded(pilot, app, ("hebdo",))
            app.query_one("#rows").focus()
            await pilot.press("enter")
            self.assertIsNotNone(app.page.detail)
            await pilot.press("escape")
            self.assertIsNone(app.page.detail)
            await pilot.press("alt+left")
            self.assertEqual(app.page.argv, ("quotidien",))
            # Mouse: dashboard card → page; back button; favourite star.
            await pilot.click("#rail", offset=(3, 0))
            await pilot.pause(0.1)
            self.assertEqual(app.page.kind, "dashboard")
            await pilot.click("#card-jour")
            await self.loaded(pilot, app, ("quotidien",))
            await pilot.click("#pin")
            self.assertIn(("quotidien",), app.favorites)
            await pilot.click("#back")
            self.assertEqual(app.page.kind, "dashboard")
            texts = self.option_texts(app, "favorites")
            self.assertTrue(any("Quotidiennes" in text for text in texts), texts)


class SearchAndSettingsJourney(Journey):
    async def test_universal_search_finds_names_with_typos_and_opens_the_fiche(self):
        import json
        from guide_ffxiv import search
        index = self.guide.bridge.parent / "cache" / "statique"
        index.mkdir(parents=True)
        (index / "noms.json").write_text(json.dumps({"languages": ["fr", "en", "de", "ja"], "entries": [
            ["quete", 66748, "La maison de mes rêves à Lavandière", "Dream Home", "", ""],
            ["objet", 5106, "Minerai de cuivre", "Copper Ore", "Kupfererz", "銅鉱"],
            ["carte", 300, "Météion", "Meteion", "", ""]]}), encoding="utf-8")
        search.NAMES = search.NameIndex()
        hits = search.NAMES.search("meteon")                         # typo, no accent
        self.assertEqual(hits[0].label, "Météion")
        self.assertEqual(search.NAMES.search("copper ore")[0].argv, ("objet", "5106"))
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            await pilot.click("#search")
            await self.wait(pilot, lambda: type(app.screen).__name__ == "CommandPalette", "la recherche s’ouvre")
            await pilot.press(*"maison de mes reves")
            await pilot.pause(0.4)
            await pilot.press("enter")
            if type(app.screen).__name__ == "CommandPalette":
                await pilot.press("enter")
            await self.loaded(pilot, app, ("quete", "66748"))
            self.assertEqual(app.page.title, "La maison de mes rêves à Lavandière")

    async def test_settings_persist_theme_density_and_marker_shortcut(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.open_space("reglages")
            await self.wait(pilot, lambda: app.page.kind == "settings")
            app.query_one("#set-theme").value = "jade"
            app.query_one("#set-density").value = "confort"
            app.query_one("#set-key").value = "f9"
            app.query_one("#save-settings").focus()
            await pilot.press("enter")
            await self.wait(pilot, lambda: "theme" in paths.settings(), "les réglages sont enregistrés")
            saved = paths.settings()
            self.assertEqual((saved["theme"], saved["densite"], saved["raccourci_marqueurs"]), ("jade", "confort", "f9"))
            self.assertTrue(app.screen.has_class("theme-jade") and app.screen.has_class("confort"))
            await pilot.press("f9")
            await self.wait(pilot, lambda: ("carte", "efface") in self.guide.sent, "la nouvelle touche efface les marqueurs")
        again = Cockpit()
        async with again.run_test(size=self.size) as pilot:
            self.assertTrue(again.screen.has_class("theme-jade"))
            self.assertEqual(again.marker_binding, "f9")


class LanguageJourney(Journey):
    async def test_settings_language_choice_is_saved_and_the_environment_stays_first(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.open_space("reglages")
            await self.wait(pilot, lambda: app.page.kind == "settings")
            choice = app.query_one("#set-language")
            self.assertEqual([value for _label, value in choice._options if value is not Select.BLANK], ["fr", "en", "de", "ja"])
            self.assertIn("FFXIV_GUIDE_LANG", app.query_one("#set-language-note").render().plain)  # the tests run with it set
            choice.value = "de"
            app.query_one("#save-settings").focus()
            await pilot.press("enter")
            await self.wait(pilot, lambda: paths.settings().get("langue") == "de", "la langue est enregistrée")
            self.assertEqual(app.query_one("#lbl-language").render().plain, "Langue")   # FFXIV_GUIDE_LANG=fr stays first


class NewsJourney(Journey):
    async def test_dashboard_news_world_status_follow_and_markers_still_there(self):
        import tempfile
        from guide_ffxiv import lodestone
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        data_dir = patch_data_dir = __import__("unittest.mock", fromlist=["patch"]).patch.object(lodestone.paths, "data_dir", lambda: Path(folder.name))
        patch_data_dir.start()
        self.addCleanup(patch_data_dir.stop)
        app = Cockpit()
        async with app.run_test(size=(140, 44)) as pilot:
            await self.wait(pilot, lambda: app.news_reply is not None, "les actualités se chargent en arrière-plan")
            events = str(app.query_one("#card-evenements-ffxiv").query_one(".card-body").render())
            self.assertIn("FINAL FANTASY XVI", events)
            self.assertIn("fin mer. 09/12", events)
            agenda = str(app.query_one("#card-agenda").query_one(".card-body").render())
            self.assertIn("Maintenance de tous les Mondes", agenda)
            self.assertIn("Cerberus", str(app.query_one("#status").render()))
            wallet_card = app.query_one("#card-portefeuille").query_one(".card-body")
            await self.wait(pilot, lambda: "gils" in str(wallet_card.render()), "le portefeuille se remplit")
            wallet = str(wallet_card.render())
            self.assertIn("1 919 092 gils", wallet)
            self.assertLess(wallet.index("poétique"), wallet.index("Sceau"), "la monnaie au plafond vient d’abord")
            await pilot.click("#card-evenements-ffxiv")
            await self.loaded(pilot, app, ("actualites",))
            self.assertEqual(app.page.section, "en-cours")
            collab = next(index for index, row in enumerate(app.rows) if "FINAL FANTASY XVI" in row.title)
            table = app.query_one("#rows")
            table.focus()
            table.move_cursor(row=collab)
            await pilot.press("enter")
            details = " ".join(app.rows[collab].details)
            self.assertIn("texte officiel", details)
            self.assertIn("9 décembre 2026", details)
            await self.choose(pilot, app, "drawer-actions", "Suivre")
            await self.wait(pilot, lambda: len(lodestone.followed()) == 1, "l’événement est suivi")
            self.assertTrue(any(row.cells[1].startswith("★ ") for row in app.rows))
            self.assertTrue(app.query_one("#clear-markers").display)
            page = app.page
            await pilot.press("f8")
            await self.wait(pilot, lambda: ("carte", "efface") in self.guide.sent)
            self.assertIs(app.page, page)


class PersonalisationJourney(Journey):
    async def test_home_modules_resume_markers_indicator_and_ascii(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            # Resume: the last fiche comes back as it was, without a new request.
            app.open_command(("objet", "5106"))
            await self.loaded(pilot, app, ("objet", "5106"))
            item_page = app.page
            app.open_space("accueil")
            await pilot.pause(0.2)
            self.assertIn("Minerai de cuivre", str(app.query_one("#card-reprendre").query_one(".card-body").render()))
            sent = len(self.guide.sent)
            await pilot.click("#card-reprendre")
            self.assertIs(app.page, item_page)
            self.assertEqual(len(self.guide.sent), sent)
            # Markers placed by the guide: count confirmed by the plugin, list reachable, cleared with the global button.
            app.open_command(("carte", "vents", "Kozama'uka"))
            await self.loaded(pilot, app, ("carte", "vents", "Kozama'uka"))
            info = app.query_one("#markers-info")
            self.assertTrue(info.has_class("-on"))
            self.assertIn("12", str(info.label))
            markers_page = app.page
            app.open_space("accueil")
            await pilot.click("#markers-info")
            self.assertIs(app.page, markers_page)
            await pilot.click("#clear-markers")
            await self.wait(pilot, lambda: not info.has_class("-on"), "après effacement confirmé, l’indicateur disparaît")
            # Home modules: hide one, move one first, persisted.
            app.open_space("reglages")
            await self.wait(pilot, lambda: app.page.kind == "settings")
            modules = app.query_one("#set-modules")
            keys = [key for key, _ in app.module_draft]
            modules.focus()
            modules.highlighted = keys.index("alertes")
            await pilot.press("enter")                                  # hide « Alertes »
            modules.highlighted = keys.index("agenda")
            for _ in range(keys.index("agenda")):
                await pilot.press("alt+up")                             # « Agenda » first
            app.query_one("#set-ascii").value = True
            app.query_one("#save-settings").focus()
            await pilot.press("enter")
            await self.wait(pilot, lambda: paths.settings().get("accueil") is not None, "accueil enregistré")
            saved = paths.settings()["accueil"]
            self.assertEqual(saved[0], "agenda")
            self.assertNotIn("alertes", saved)
            self.assertFalse(app.query_one("#card-alertes").display)
            self.assertEqual(app.query_one("#cards").children[0].id, "card-agenda")
            # ASCII mode: no special glyph left in the checklist.
            app.open_command(("quotidien",))
            await self.loaded(pilot, app, ("quotidien",))
            table = app.query_one("#rows")
            glyphs = "".join(str(table.get_cell_at((row, 0))) for row in range(table.row_count))
            self.assertTrue(glyphs and all(char in "*v~ox8?" for char in glyphs), glyphs)


class ClaudeJourney(Journey):
    async def test_ai_answer_is_labelled_and_links_to_verified_fiches_and_quota_is_explained(self):
        from unittest.mock import patch as mock_patch
        answers = iter([
            tui.Reply(True, ["Pour la débloquer, regarde `ffxiv-guide quete 66748` puis `objet 5106`."], 0.5, "avec le guide"),
            tui.Reply(False, [tui.claude_error("Error: usage limit reached")], 0.1, ""),
        ])

        async def fake_claude(question, with_guide=True):
            return next(answers)

        with mock_patch.object(tui, "ask_claude", fake_claude), mock_patch.object(tui, "claude_ready", lambda: True), \
                mock_patch.object(tui, "assistant_mode", lambda: "claude"):
            app = Cockpit()
            async with app.run_test(size=self.size) as pilot:
                app.handle_input("pourquoi cette quête est-elle bloquée chez moi ?")
                await self.wait(pilot, lambda: not app.page.loading and app.page.claude, "Claude répond")
                self.assertIn("non vérifiée", app.pres.summary.plain)
                links = self.option_texts(app, "fiche-links")
                self.assertTrue(any("quete 66748" in text for text in links), links)
                await self.choose(pilot, app, "fiche-links", "quete 66748")
                await self.loaded(pilot, app, ("quete", "66748"))
                app.handle_input("et pour la monture que me manque-t-il exactement ?")
                await self.wait(pilot, lambda: not app.page.loading and app.page.claude, "deuxième réponse")
                self.assertIn("Quota de Claude atteint", " ".join(app.page.replies[0].lines))
                self.assertIn("fonctions locales", " ".join(app.page.replies[0].lines))


class ChatGPTPromptJourney(Journey):
    async def test_free_question_gives_a_prompt_to_copy_and_never_calls_claude(self):
        from unittest.mock import patch as mock_patch

        async def no_claude(question, with_guide=True):
            raise AssertionError("Claude ne doit pas être appelé en mode ChatGPT")

        with mock_patch.object(tui, "ask_claude", no_claude), mock_patch.object(tui, "assistant_mode", lambda: "chatgpt"):
            app = Cockpit()
            copied = []
            app.copy_to_clipboard = copied.append
            async with app.run_test(size=self.size) as pilot:
                app.open_command(("objet", "5106"))
                await self.loaded(pilot, app, ("objet", "5106"))
                app.handle_input("est-ce que ça vaut le coup de le revendre ou de le garder ?")
                await self.wait(pilot, lambda: not app.page.loading and app.page.claude, "le prompt est prêt")
                self.assertEqual(app.page.title, "Prompt ChatGPT")
                prompt = app.page.replies[0].extra["prompt"]
                self.assertIn("Ma question : est-ce que ça vaut le coup", prompt)
                self.assertIn("### Page ouverte dans le guide — ffxiv-guide objet 5106", prompt, "la page ouverte est jointe")
                self.assertEqual(copied, [prompt], "copié tout seul dans le presse-papiers")
                self.assertIn("rien n’a été envoyé", app.pres.summary.plain)
                links = self.option_texts(app, "fiche-links")
                self.assertTrue(any("Copier le prompt" in text for text in links), links)
                self.assertTrue(any("objet 5106" in text for text in links), links)
                # Something the guide cannot answer also becomes a prompt (no "je n’ai pas compris").
                app.handle_input("zzqx ?")
                await self.wait(pilot, lambda: not app.page.loading and app.page.text == "zzqx ?", "réponse")
                self.assertTrue(app.page.claude and "Ma question : zzqx ?" in app.page.replies[0].extra.get("prompt", ""), (app.page.claude, app.page.replies[0].lines))


class PastedCommandTest(unittest.TestCase):
    def test_shell_command_typed_in_the_cockpit_runs_the_command(self):
        # Seen in use: "ffxiv-guide --json carte quete 65968" became a ChatGPT prompt instead of the command.
        for text in ("ffxiv-guide --json carte quete 65968", "ff14 carte quete 65968", "--json carte quete 65968"):
            plan = tui.plan_for(text)
            self.assertEqual(plan.attempts, [["carte", "quete", "65968"]], text)
            self.assertIsNone(plan.question, text)


class CopyPageJourney(Journey):
    async def test_every_result_page_copies_its_command_and_data(self):
        app = Cockpit()
        copied = []
        app.copy_to_clipboard = copied.append
        async with app.run_test(size=(150, 44)) as pilot:
            app.open_command(("objet", "5106"))
            await self.loaded(pilot, app, ("objet", "5106"))
            self.assertTrue(app.query_one("#copy-page").display)
            await pilot.pause()  # let the button get its place before clicking (slow CI runners clicked too early)
            await pilot.click("#copy-page")
            await self.wait(pilot, lambda: copied, "la page est copiée")
            self.assertTrue(copied[0].startswith("$ ffxiv-guide objet 5106\n"), copied[0][:60])
            self.assertIn(app.page.replies[0].lines[0], copied[0])
            await pilot.press("ctrl+y")
            await self.wait(pilot, lambda: len(copied) == 2, "Ctrl+Y copie aussi")
            # Tables: every row of every table, not only the guide's first lines.
            app.open_command(("nettoyage",))
            await self.loaded(pilot, app, ("nettoyage",))
            await pilot.press("ctrl+y")
            await self.wait(pilot, lambda: len(copied) == 3, "page tableau copiée")
            for title in ("## À vendre au PNJ", "## À vérifier toi-même", "## Protégés", "Minerai de cuivre | blanc", "Teinture de test"):
                self.assertIn(title.split(" | ")[0], copied[2])
            # Home: every card (wallet, deadlines…).
            app.open_space("accueil")
            await self.wait(pilot, lambda: app.page.kind == "dashboard", "accueil")
            await pilot.press("ctrl+y")
            await self.wait(pilot, lambda: len(copied) == 4, "accueil copié")
            self.assertIn("tableau de bord", copied[3])
            self.assertIn("## ", copied[3])


class FarmTrackingTest(unittest.TestCase):
    def test_session_gain_rate_and_net_change(self):
        from unittest.mock import patch as mock_patch
        from guide_ffxiv import farmsuivi, paths as guide_paths
        with tempfile.TemporaryDirectory() as folder, mock_patch.object(guide_paths, "data_dir", lambda: Path(folder)):
            self.assertIsNone(farmsuivi.load())
            farmsuivi.start(1_000_000, now=1000)
            info = farmsuivi.record(1_030_000, now=1000 + 30 * 60)
            self.assertEqual(info["gain"], 30_000)
            self.assertEqual(info["parHeure"], 60_000)
            self.assertIn("+30 000 gils", farmsuivi.text(info)[0])
            self.assertIn("variation nette", farmsuivi.text(info)[0])
            farmsuivi.save(None)
            self.assertIsNone(farmsuivi.record(2_000_000))


class QuestFicheJourney(Journey):
    async def test_quest_fiche_destination_rewards_unlocks_and_anti_spoiler(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            app.open_command(("quete", "68911"))
            await self.loaded(pilot, app, ("quete", "68911"))
            body = app.pres.body.plain
            self.assertIn("Le Mord qui travaillait trop", body)
            self.assertNotIn("\ue0be", body, "les icônes privées du jeu sont retirées")
            self.assertIn("Fin : Ghun Gun — Amh Araeng (X 33.1 · Y 7.8)", body)
            self.assertIn("Débloque :", body)
            self.assertIn("Vol · Amh Araeng", body)
            # Main scenario quest not finished: shown normally, then masked with the anti-spoiler setting.
            app.open_command(("quete", "68067"))
            await self.loaded(pilot, app, ("quete", "68067"))
            self.assertIn("Deux tribus, une déesse", app.pres.body.plain)
            self.assertIn("Récompenses :", app.pres.body.plain)
            self.assertIn("(au choix)", app.pres.body.plain)
            app.options["anti_spoiler"] = True
            app.apply_options()
            app.open_command(("quete", "68067"))
            await self.wait(pilot, lambda: not app.page.loading and app.page.replies, "fiche relue")
            self.assertNotIn("Deux tribus", app.pres.body.plain)
            self.assertIn("masquée", app.page.title)
            self.assertTrue(all("Lakshmi" not in label for label in self.option_texts(app, "fiche-links")))
            await pilot.press("alt+left")
            self.assertEqual(app.page.argv, ("quete", "68067"))

    async def test_hunt_bills_rewards_currency_vendor_and_possible_points(self):
        app = Cockpit()
        async with app.run_test(size=self.size) as pilot:
            app.open_command(("chasse", "--liste"))
            await self.loaded(pilot, app, ("chasse", "--liste"))
            self.assertEqual(app.rows[0].title, "Diacre")
            self.assertIn("25 Centurio", str(app.rows[0].cells[4]))
            details = " ".join(app.rows[0].details)
            self.assertIn("apparitions possibles, pas une position en direct", details)
            labels = [label for label, _, _ in app.rows[0].actions]
            self.assertTrue(any(label.startswith("Marchand : Gadfrid") for label in labels), labels)
            self.assertNotIn(("carte", "efface"), self.guide.sent)


class AroundJourney(Journey):
    async def test_around_me_categories_actions_and_mission_fiche(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            body = app.query_one("#card-autour").query_one(".card-body")
            await self.wait(pilot, lambda: "Kozama'uka" in str(body.render()), "la carte Autour de moi se remplit")
            self.assertIn("9 quête(s) bleue(s) restante(s)", str(body.render()))
            await pilot.click("#card-autour")
            await self.loaded(pilot, app, ("autour", "ici"))
            self.assertEqual(app.space_for(app.page), "quetes")
            titles = [row.title for row in app.rows]
            self.assertEqual(titles[:3], ["Quêtes", "Vents éthérés", "Panoramas"])
            quests = app.rows[0]
            self.assertEqual(quests.cells[1], "0/49")
            self.assertIn("Ensemble compté", quests.details[0])
            marks = next(row for row in app.rows if row.title == "Marques de chasse")
            self.assertIn("jamais une position en direct", marks.details[0])
            winds = titles.index("Vents éthérés")
            table = app.query_one("#rows")
            table.focus()
            table.move_cursor(row=winds)
            await pilot.press("enter")
            await self.choose(pilot, app, "drawer-actions", "Vents et quêtes de vol")
            await self.loaded(pilot, app, ("vol", "Kozama'uka"))
            await pilot.press("alt+left")
            self.assertEqual(app.page.argv, ("autour", "ici"))
            app.open_command(("mission", "Sastasha"))
            await self.loaded(pilot, app, ("mission", "Sastasha"))
            fiche = app.pres.body.plain
            self.assertIn("Groupe : 4 joueur(s) (1 tank, 1 soigneur, 2 DPS)", fiche)
            self.assertIn("renforts de mission", fiche)
            self.assertIn("non répertoriée", fiche, "pas de quête de déblocage inventée")


class ItemRelationsJourney(Journey):
    async def test_weapon_cost_component_upgrade_and_back(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            app.open_command(("objet", "40090"))
            await self.loaded(pilot, app, ("objet", "40090"))
            body = app.pres.body.plain
            self.assertIn("Épine de Polaris améliorée", body)
            self.assertIn("niveau d’objet 660", body)
            self.assertIn("Statistiques :", body)
            self.assertIn("S’obtient par échange", body)
            self.assertIn("Améliorations", body)
            self.assertIn("Épine de Polaris magnifiée", body)
            self.assertNotIn("Gil 430", body, "aucun coût en mémoquartz affiché comme des gils")
            links = self.option_texts(app, "fiche-links")
            self.assertTrue(any(text.startswith("› Version améliorée : Épine de Polaris magnifiée") for text in links), links)
            self.assertTrue(any("Ajouter à ma liste" in text for text in links))
            component = next(text for text in links if "Composant :" in text)
            await self.choose(pilot, app, "fiche-links", component.split("› ", 1)[-1][:30])
            await self.wait(pilot, lambda: not app.page.loading and app.page.argv[0] == "objet" and app.page.argv[1] != "40090", "le composant s’ouvre")
            await pilot.press("alt+left")
            self.assertEqual(app.page.argv, ("objet", "40090"), "retour à l’arme initiale")

    async def test_currency_fiche_balance_trades_and_vendors(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            app.open_command(("monnaie", "28"))
            await self.loaded(pilot, app, ("monnaie", "28"))
            self.assertIn("solde non lu", app.pres.summary.plain, "un solde non lu n’est pas affiché comme 0")
            self.assertEqual([table.key for table in app.pres.tables], ["echanges", "marchands"])
            self.assertTrue(app.rows and app.rows[0].actions[0][1][0] == "objet")


class EquipmentJourney(Journey):
    async def test_home_card_and_upgrade_path(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            body = app.query_one("#card-equipement").query_one(".card-body")
            await self.wait(pilot, lambda: "Niveau d’objet 660" in str(body.render()), "la carte Équipement se remplit")
            text = str(body.render())
            self.assertIn("1 pièce(s) améliorable(s)", text)
            self.assertIn("composants manquants", text)
            self.assertIn("3 emplacement(s) de matéria libre(s)", text)
            app.open_command(("equipement",))      # same command the card opens
            await self.loaded(pilot, app, ("equipement",))
            weapon = app.rows[0]
            self.assertIn("Amélioration : Épine de Polaris magnifiée", " ".join(weapon.details))
            self.assertTrue(any(argv == ("objet", "41679") for _, argv, _ in weapon.actions), weapon.actions)


class HomeOrderJourney(Journey):
    def test_new_modules_appear_after_a_saved_order_hidden_ones_stay_hidden(self):
        app = Cockpit()
        app.options["accueil"] = ["jour", "echeances"]
        app.options["accueil_connus"] = ["jour", "echeances", "semaine"]          # "semaine" was hidden on purpose
        order = app.home_order()
        self.assertEqual(order[:2], ["jour", "echeances"])
        self.assertNotIn("semaine", order)
        self.assertIn("equipement", order, "un module ajouté après l’enregistrement apparaît")
        app.options["accueil_connus"] = None                                       # older config: only the saved list
        self.assertIn("semaine", app.home_order())


class FestivalsJourney(Journey):
    async def test_game_festivals_and_official_events_side_by_side(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            app.open_command(("evenements",))
            await self.loaded(pilot, app, ("evenements",))
            self.assertEqual([table.key for table in app.pres.tables], ["fetes", "officiels"])
            self.assertEqual(app.rows[0].title, "Avalanche de mots")
            self.assertTrue(any(argv == ("quete", "70999") for _, argv, _ in app.rows[0].actions))
            official = app.pres.tables[1].rows[0]
            self.assertEqual(official.title, "Événement collaboratif de test")
            kinds = [kind for _, _, kind in official.actions]
            self.assertIn("web", kinds)
            self.assertIn("follow", kinds)
            self.assertTrue(any("texte officiel" in line for line in official.details), "la date vient du texte officiel")


class CleanupJourney(Journey):
    async def test_simulation_tabs_reasons_totals_and_keep_action(self):
        app = Cockpit()
        async with app.run_test(size=(150, 44)) as pilot:
            app.open_space("economie")
            app.open_command(("nettoyage",))
            await self.loaded(pilot, app, ("nettoyage",))
            self.assertEqual([table.key for table in app.pres.tables], ["vendre", "verifier", "marche", "proteges"])
            summary = app.pres.summary.plain
            self.assertIn("Simulation — rien n’est vendu", summary)
            self.assertIn("2 place(s) libérée(s)", summary)
            self.assertIn("le plugin ne vend jamais", summary)
            first = app.rows[0]
            self.assertIn("faible valeur", first.cells[5])
            table = app.query_one("#rows")
            table.focus()
            table.move_cursor(row=0)
            await pilot.press("enter")
            sent = len(self.guide.sent)
            await self.choose(pilot, app, "drawer-actions", "Toujours garder")
            await self.wait(pilot, lambda: ("nettoyage", "garder", "5106") in self.guide.sent, "la règle « garder » est envoyée")
            await self.wait(pilot, lambda: self.guide.sent.count(("nettoyage",)) >= 2, "la simulation est relancée")
            self.assertGreater(len(self.guide.sent), sent)
            # Page switch, one click (seen in use: settings must be reachable from the software, ON/OFF).
            button = app.query_one("#pbtn-0")
            self.assertTrue(button.display)
            self.assertEqual(str(button.label), "Couleurs en jeu : OFF")
            await pilot.click("#pbtn-0")
            await self.wait(pilot, lambda: ("nettoyage", "surbrillance", "oui") in self.guide.sent, "le bouton ON/OFF envoie le réglage")
            self.assertEqual(str(app.query_one("#pbtn-1").label), "Profil farm de montures : OFF")


if __name__ == "__main__":
    unittest.main()
