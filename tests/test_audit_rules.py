"""Règles de l'audit du 30/11 : une relecture ne rejoue jamais une action, et l'assistant ne lance aucune action."""
import asyncio
import os
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "terminal"))

from guide_ffxiv import cli, tui
from guide_ffxiv.commands import is_effect, needs_confirmation, reload_argv


class ReloadRuleTest(unittest.TestCase):
    def test_actions_reload_as_their_state(self):
        self.assertEqual(reload_argv(("farmdonjon", "doma")), ("farmdonjon", "etat"))
        self.assertEqual(reload_argv(("cache", "reconstruire")), ("cache", "statut"))
        self.assertEqual(reload_argv(("activite", "mini-cactpot", "--fait")), ("activite", "mini-cactpot"))
        self.assertEqual(reload_argv(("liste", "vide")), ("liste",))
        self.assertEqual(reload_argv(("nettoyage", "garder", "5")), ("nettoyage",))
        self.assertEqual(reload_argv(("suivi", "retire", "x")), ("suivi",))

    def test_reads_stay_untouched(self):
        for argv in (("quotidien",), ("farmdonjon",), ("farmdonjon", "etat"), ("cache", "statut"), ("nettoyage",), ("farmgils",)):
            self.assertEqual(reload_argv(argv), argv)
            self.assertFalse(is_effect(argv), argv)

    def test_effects_and_confirmations(self):
        self.assertTrue(is_effect(("carte", "efface")))
        self.assertTrue(needs_confirmation(("liste", "vide")))
        self.assertTrue(needs_confirmation(("gainfarm", "arrete")))


class AssistantGuardTest(unittest.TestCase):
    def test_assistant_never_runs_actions(self):
        self.assertFalse(cli.assistant_read_only({"mode": "nettoyage", "query": "garder 5"}))
        self.assertFalse(cli.assistant_read_only({"mode": "farmdonjon", "query": "doma"}))
        self.assertTrue(cli.assistant_read_only({"mode": "quotidien", "query": ""}))

    def test_free_sentence_never_triggers_an_action(self):
        os.environ.setdefault("FFXIV_GUIDE_TEST", "1")
        plan, replies, _assistant = asyncio.run(tui.answer("comment effacer une note", use_claude=False))
        if any(is_effect(args) for args in plan.attempts):
            self.assertFalse(replies[0].ok)
            self.assertIn("action", " ".join(replies[0].lines))


if __name__ == "__main__":
    unittest.main()
