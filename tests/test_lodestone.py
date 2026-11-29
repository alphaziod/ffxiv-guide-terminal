"""Official Lodestone news: date reading, classification, honesty, world status, follows and alerts."""

import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "terminal"))
sys.path.insert(0, str(Path(__file__).resolve().parent))

from cockpit_fake import NEWS_NOW, lodestone_snapshot
from guide_ffxiv import lodestone
import os as _os
_os.environ.setdefault("FFXIV_GUIDE_LANG", "fr")  # the tests read the French texts


class DatesTest(unittest.TestCase):
    def test_official_sentences(self):
        start, end, sentence = lodestone.read_dates(
            "Période de l'événementDu mercredi 18 novembre 2026 à 9h00 au mercredi 9 décembre 2026 à 15h59 (heure de Paris)")
        self.assertEqual((start, end), ("2026-11-18T09:00:00+01:00", "2026-12-09T15:59:00+01:00"))
        self.assertIn("18 novembre 2026", sentence)
        start, end, _ = lodestone.read_dates("[Date et heures] Le 1er décembre 2026 de 7h à 11h (heure de Paris)")
        self.assertEqual((start, end), ("2026-12-01T07:00:00+01:00", "2026-12-01T11:00:00+01:00"))
        start, end, _ = lodestone.read_dates("Du 9 novembre 2026 à 11h jusqu'au 10 novembre 2026 à 10h15 (heure de Paris)")
        self.assertEqual(end, "2026-11-10T10:15:00+01:00")
        start, end, _ = lodestone.read_dates("revient dès le mardi 1er décembre 2026 !")
        self.assertEqual((start, end), ("2026-12-01T00:00:00+01:00", None))
        self.assertEqual(lodestone.stated_hours("revient dès le mardi 1er décembre 2026 !", "from"), (False, False))
        start, _, _ = lodestone.read_dates("Vendredi 4 décembre 2026 à 12h (heure de Paris)")
        self.assertEqual(start, "2026-12-04T12:00:00+01:00")
        self.assertEqual(lodestone.read_dates("Une grande nouvelle arrive bientôt !"), (None, None, ""))
        # Summer time is applied from the date itself.
        self.assertEqual(lodestone.read_dates("Le 15 juillet 2026 de 7h à 11h")[0], "2026-07-15T07:00:00+02:00")

    def test_classification(self):
        self.assertEqual(lodestone.classify("Maintenance de tous les Mondes (1er déc.)", "news"), "maintenance")
        self.assertEqual(lodestone.classify("94e lettre du producteur LIVE le 4 décembre !", "topics"), "live")
        self.assertEqual(lodestone.classify('La Collection Mog Mog "Astronomie Kupo" débute', "topics"), "mogmog")
        self.assertEqual(lodestone.classify("Retour de l'événement collaboratif FFXIV x FFXVI !", "topics"), "evenement")


class ReportTest(unittest.TestCase):
    def test_real_feeds_of_28_november(self):
        snapshot = lodestone_snapshot()
        ids = [entry.id for entry in snapshot.entries]
        self.assertEqual(len(ids), len(set(ids)), "chaque annonce garde son propre identifiant")
        lines, data = lodestone.report(snapshot, NEWS_NOW, "Cerberus")
        current = {item["titre"]: item for item in data["enCours"]}
        collab = next(item for title, item in current.items() if "FINAL FANTASY XVI" in title)
        self.assertEqual(collab["fin"], "2026-12-09T15:59:00+01:00")
        self.assertIn("fin mer. 09/12", collab["quand"])
        self.assertTrue(collab["lien"].startswith("https://fr.finalfantasyxiv.com/lodestone/topics/detail/"))
        maintenance = data["maintenances"][0]
        self.assertEqual((maintenance["debut"], maintenance["fin"]), ("2026-12-01T07:00:00+01:00", "2026-12-01T11:00:00+01:00"))
        self.assertNotIn(maintenance["id"], [item["id"] for item in data["aVenir"]], "pas de doublon maintenance / à venir")
        mog = next(item for item in data["aVenir"] if item["type"] == "mogmog")
        self.assertEqual(mog["quand"], "début mar. 01/12", "sans heure dans le texte, aucune heure n’est inventée")
        self.assertIsNone(mog["fin"])
        self.assertEqual(data["monde"]["name"], "Cerberus")
        self.assertEqual(data["monde"]["status"], "En ligne")
        self.assertTrue(any("Sources :" in line for line in lines))
        # An announcement without a date is never shown as dated.
        undated = [item for item in data["toutes"] if not item["debut"] and not item["fin"]]
        self.assertTrue(undated and all(item["quand"] == "date non annoncée dans le Lodestone" for item in undated))

    def test_world_status_page(self):
        worlds = lodestone.parse_worlds((Path(__file__).parent / "fixtures" / "lodestone-worldstatus.html").read_text(encoding="utf-8"))
        self.assertGreater(len(worlds), 70)
        light = next(world for world in worlds if world.name == "Twintania")
        self.assertEqual(light.center, "Light", "le centre de données vient de la page officielle")


class OfficialEventsTest(unittest.TestCase):
    """`evenements` adds the running official events (collaborations are not game festivals)."""

    def entry(self, ident, title, when, start=None, end=None):
        return lodestone.Entry(ident, "evenement", title, "https://example.invalid/" + ident, "", "", start, end, "", "topics", when)

    def test_running_events_only_and_one_moment_ends(self):
        now = datetime(2026, 11, 28, 12, 0, tzinfo=timezone.utc)
        snapshot = lodestone.Snapshot("fr", fetched=now.timestamp() - 600, entries=[
            self.entry("a", "Événement collaboratif", "range", "2026-11-18T08:00:00+00:00", "2026-12-09T14:59:00+00:00"),
            self.entry("b", "Diffusion du festival", "at", "2026-11-25T15:00:00+00:00"),
            self.entry("c", "Événement à venir", "range", "2026-12-15T08:00:00+00:00", "2026-12-20T08:00:00+00:00"),
        ])
        with patch.object(lodestone.time, "time", return_value=now.timestamp()):
            lines, events = lodestone.official_events(snapshot, now)
        self.assertEqual([event["titre"] for event in events], ["Événement collaboratif"])
        self.assertIn("copie d’il y a 10 min", lines[0])
        self.assertEqual(snapshot.entries[1].state(now), "terminé", "un moment passé de 3 jours n’est plus « en cours »")
        self.assertEqual(snapshot.entries[1].state(datetime(2026, 11, 25, 16, 0, tzinfo=timezone.utc)), "en cours")

    def test_never_downloaded_says_so(self):
        lines, events = lodestone.official_events(lodestone.Snapshot("fr"), datetime(2026, 11, 28, tzinfo=timezone.utc))
        self.assertEqual(events, [])
        self.assertIn("pas encore lues", lines[0])


class FollowAndAlertTest(unittest.TestCase):
    def test_follow_reminders_and_new_announcements(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(lodestone.paths, "data_dir", lambda: Path(folder)):
            snapshot = lodestone_snapshot()
            _, data = lodestone.report(snapshot, NEWS_NOW)
            collab = next(item for item in data["enCours"] if "FINAL FANTASY XVI" in item["titre"])
            self.assertTrue(lodestone.toggle_follow(collab))
            self.assertIn(collab["id"], lodestone.followed())
            seen = {entry.id for entry in snapshot.entries}
            near_end = datetime(2026, 12, 9, 6, 0, tzinfo=timezone.utc)
            alerts = lodestone.alerts(snapshot, near_end, seen)
            self.assertTrue(any(alert["id"].startswith(f"lodestone:fin:{collab['id']}") for alert in alerts))
            self.assertFalse(any(alert["kind"] == "lodestone" for alert in alerts), "rien de nouveau : pas de notification")
            before = datetime(2026, 12, 1, 5, 30, tzinfo=timezone.utc)
            self.assertTrue(any(alert["kind"] == "maintenance" for alert in lodestone.alerts(snapshot, before, seen)))
            self.assertFalse(lodestone.toggle_follow(collab))


if __name__ == "__main__":
    unittest.main()
