import json
import os
import re
import unittest
from pathlib import Path
from unittest.mock import patch

os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")  # the other tests read the French texts

from guide_ffxiv import i18n

TERMINAL_LOCALES = Path(i18n.__file__).resolve().parent / "locales"
PLUGIN_LOCALES = Path(__file__).resolve().parents[1] / "Plugin" / "Locales"
PLACEHOLDER = re.compile(r"\{[^{}]*\}")


class CatalogueTest(unittest.TestCase):
    def check(self, folder):
        catalogues = {lang: json.loads((folder / f"{lang}.json").read_text(encoding="utf-8")) for lang in ("en", "de", "ja")}
        keys = set(catalogues["en"])
        for lang, catalogue in catalogues.items():
            self.assertEqual(set(catalogue), keys, f"{folder.name}/{lang}: textes manquants ou en trop")
            for french, translated in catalogue.items():
                self.assertTrue(translated.strip(), f"{lang}: traduction vide pour « {french} »")
                self.assertEqual(sorted(PLACEHOLDER.findall(french)), sorted(PLACEHOLDER.findall(translated)),
                                 f"{lang}: paramètres différents pour « {french} »")

    def test_terminal_catalogues_have_the_same_texts_and_placeholders(self):
        self.check(TERMINAL_LOCALES)

    def test_plugin_catalogues_have_the_same_texts_and_placeholders(self):
        self.check(PLUGIN_LOCALES)


class ChoiceTest(unittest.TestCase):
    def test_system_names_map_to_the_four_languages(self):
        for value, code in (("fr_FR.UTF-8", "fr"), ("de-DE", "de"), ("Japanese_Japan.932", "ja"), ("en_US", "en"),
                            ("english", "en"), ("es_ES.UTF-8", None), ("", None), (None, None)):
            self.assertEqual(i18n.normalize(value), code, value)

    def test_option_is_removed_and_exported(self):
        with patch.dict(os.environ, {}, clear=False):
            self.assertEqual(i18n.take_option(["--langue", "de", "hebdo"]), ["hebdo"])
            self.assertEqual(os.environ["FFXIV_GUIDE_LANG"], "de")
            self.assertEqual(i18n.take_option(["--langue=ja", "--json", "perso"]), ["--json", "perso"])
            self.assertEqual(i18n.current(), "ja")

    def test_unknown_system_language_falls_back_to_english(self):
        with patch.dict(os.environ, {"FFXIV_GUIDE_LANG": "", "LC_ALL": "es_ES.UTF-8", "LC_MESSAGES": "", "LANG": "", "LANGUAGE": ""}), \
                patch.object(i18n, "system_language", return_value=None), \
                patch("guide_ffxiv.paths.settings", return_value={}):
            i18n.forget()
            self.assertEqual(i18n.current(), "en")
        i18n.forget()

    def test_forms_start_with_french(self):
        self.assertEqual(i18n.forms("texte absent des catalogues")[0], "texte absent des catalogues")

    def test_translation_and_values(self):
        with patch.dict(os.environ, {"FFXIV_GUIDE_LANG": "fr"}):
            self.assertEqual(i18n._("niveau {niveau}", niveau=90), "niveau 90")


if __name__ == "__main__":
    unittest.main()
