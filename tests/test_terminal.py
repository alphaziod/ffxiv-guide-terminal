import json
import os
import sys
from pathlib import Path
import subprocess
import tempfile
import time
import unittest
import os as _os
_os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")  # the tests read the French texts

CLI = Path(__file__).resolve().parents[1] / "ffxiv-guide"
# Run through the current Python so the test also works on Windows (no shebang there).
RUN = [sys.executable, str(CLI)]
# On Windows the terminal sends no IANA zone: the plugin uses the machine's own zone.
ZONE = None if os.name == "nt" else "Europe/Paris"


class TerminalTest(unittest.TestCase):
    def test_terminal_sends_query_and_reads_response(self):
        self.assert_request(["suite", "Hildibrand"], {"version": 1, "mode": "suite", "query": "Hildibrand"})

    def test_terminal_sends_zone_filters(self):
        self.assert_request(
            ["zone", "Noscea orientale", "--rouges", "--etherite", "Port-aux-Vins"],
            {"version": 1, "mode": "zone", "query": "Noscea orientale", "couleur": "rouge", "etherite": "Port-aux-Vins"},
        )

    def test_terminal_sends_flight_query(self):
        self.assert_request(
            ["vol", "Steppe d’Azim"], {"version": 1, "mode": "vol", "query": "Steppe d’Azim"}
        )

    def test_terminal_sends_boss_and_mission(self):
        self.assert_request(
            ["butin", "Denn dent-d’orque", "--mission", "Sastasha"],
            {"version": 1, "mode": "butin", "query": "Denn dent-d’orque", "mission": "Sastasha"},
        )

    def test_terminal_sends_sale_threshold(self):
        self.assert_request(["vente", "--min", "5000"], {"version": 1, "mode": "vente", "query": "", "minimum": 5000})

    def test_terminal_sends_transform_query(self):
        self.assert_request(["transfo", "Minerai", "de", "cuivre"], {"version": 1, "mode": "transfo", "query": "Minerai de cuivre"})

    def test_terminal_sends_map_target(self):
        self.assert_request(["carte", "vents", "ici"], {"version": 1, "mode": "carte", "query": "ici", "cible": "vents"})
        self.assert_request(["carte", "efface"], {"version": 1, "mode": "carte", "query": "", "cible": "efface"})
        # A flag at map coordinates: --coord X Y ends the zone name.
        self.assert_request(["carte", "zone", "Solution Neuf", "--coord", "22.3", "16.7"],
                            {"version": 1, "mode": "carte", "query": "Solution Neuf 22.3 16.7", "cible": "zone"})
        self.assert_request(["carte", "zone", "Solution Neuf", "22.3", "16.7"],
                            {"version": 1, "mode": "carte", "query": "Solution Neuf 22.3 16.7", "cible": "zone"})

    def test_terminal_sends_hunt(self):
        self.assert_request(["chasse"], {"version": 1, "mode": "carte", "query": "", "cible": "chasse"})

    def test_terminal_sends_activity_commands(self):
        self.assert_request(["quotidien"], {"version": 1, "mode": "quotidien", "query": ""})
        self.assert_request(["priorites"], {"version": 1, "mode": "priorites", "query": ""})
        self.assert_request(["activite", "mini-cactpot", "fait"],
                            {"version": 1, "mode": "activite", "query": "mini-cactpot", "cible": "fait"})
        self.assert_request(["activite", "revue", "de", "mode", "--annule"],
                            {"version": 1, "mode": "activite", "query": "revue de mode", "cible": "annule"})
        self.assert_request(["activite", "carnet", "khloe"], {"version": 1, "mode": "activite", "query": "carnet khloe"})
        self.assert_request(["activite", "mini-cactpot", "+1"],
                            {"version": 1, "mode": "activite", "query": "mini-cactpot", "cible": "+1"})
        self.assert_request(["priorites", "--objectif", "gils"], {"version": 1, "mode": "priorites", "query": "", "objectif": "gils"})
        self.assert_request(["economie", "--objectif", "5000000"], {"version": 1, "mode": "economie", "query": "", "objectif": "5000000"})
        self.assert_request(["contenus", "raids"], {"version": 1, "mode": "contenus", "query": "raids"})
        self.assert_request(["monnaies", "toutes"], {"version": 1, "mode": "monnaies", "query": "toutes"})

    def test_map_requires_a_name_for_quests(self):
        with tempfile.TemporaryDirectory() as tmp:
            result = subprocess.run([*RUN, "carte", "quete"], env=os.environ | {"FFXIV_GUIDE_DIR": tmp},
                                    capture_output=True, text=True, timeout=3)
            self.assertEqual(result.returncode, 2)

    def assert_request(self, arguments, expected):
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "requests").mkdir()
            (bridge / "replies").mkdir()
            (bridge / "ready").touch()
            env = os.environ | {"FFXIV_GUIDE_DIR": tmp, "TZ": "Europe/Paris"}
            expected = expected | {"fuseau": ZONE, "langue": "fr"}
            with subprocess.Popen(
                [*RUN, "--json", *arguments],
                env=env,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
            ) as process:
                try:
                    deadline = time.monotonic() + 2
                    while not (requests := list((bridge / "requests").glob("*.json"))):
                        if process.poll() is not None or time.monotonic() >= deadline:
                            self.fail("Aucune requête reçue")
                        time.sleep(0.01)
                    request = requests[0]
                    self.assertEqual(
                        json.loads(request.read_text()),
                        expected,
                    )
                    data = {"ok": True, "lines": ["4 quêtes sur 7 terminées."]}
                    response = bridge / "answer.tmp"
                    response.write_text(json.dumps(data), encoding="utf-8")
                    response.replace(bridge / "replies" / request.name)
                    output, errors = process.communicate(timeout=3)
                    self.assertEqual((process.returncode, errors), (0, ""))
                    self.assertEqual(json.loads(output), data)
                    self.assertFalse(request.exists())
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.communicate()

    def test_reports_missing_plugin(self):
        with tempfile.TemporaryDirectory() as tmp:
            result = subprocess.run(
                [*RUN, "journal"],
                env=os.environ | {"FFXIV_GUIDE_DIR": tmp},
                capture_output=True,
                text=True,
                timeout=3,
            )
            self.assertEqual(result.returncode, 1)
            self.assertIn("GuideFFXIVTerminal", result.stderr)


if __name__ == "__main__":
    unittest.main()
