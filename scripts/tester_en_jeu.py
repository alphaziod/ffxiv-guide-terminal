#!/usr/bin/env python3
"""Runs every guide command against the running game and saves each answer as a .txt file
(plus a JSON summary), so results can be checked afterwards. Works on Linux and Windows.

    python scripts/tester_en_jeu.py                 # results in ./resultats-tests/<date>/
    python scripts/tester_en_jeu.py --sans-carte    # skip the commands that open the game map

The game must be running with a character logged in and the plugin enabled.
"""

from __future__ import annotations

import json
import os
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "terminal"))
from guide_ffxiv import paths  # noqa: E402

COMMANDS: list[tuple[str, list[str]]] = [
    ("01-perso", ["perso"]), ("02-journal", ["journal"]), ("03-zone-ici", ["zone"]),
    ("04-zone-toutes-bleues", ["zone", "toutes", "--bleues"]), ("05-vol", ["vol"]),
    ("06-quete", ["quete", "65757"]), ("07-suite", ["suite", "Hildibrand"]), ("08-objet", ["objet", "Minerai de cuivre"]),
    ("09-objectif", ["objectif", "cartes au trésor 70"]), ("10-butin", ["butin", "Sastasha"]),
    ("20-vente", ["vente"]), ("21-transfo", ["transfo"]), ("22-economie", ["economie"]), ("23-gils", ["gils"]),
    ("24-monnaies", ["monnaies"]), ("25-prix", ["prix", "Minerai de cuivre"]), ("26-liquidite", ["liquidite", "Minerai de cuivre"]),
    ("27-vendeur", ["vendeur", "Minerai de cuivre"]), ("28-farmgils", ["farmgils", "--solo"]), ("29-arbitrage", ["arbitrage"]),
    ("30-investissement", ["investissement", "1000000"]),
    ("40-quotidien", ["quotidien"]), ("41-hebdo", ["hebdo"]), ("42-priorites", ["priorites"]), ("43-reset", ["reset"]),
    ("44-farm", ["farm"]), ("45-endgame", ["endgame"]), ("46-contenus", ["contenus"]), ("47-activite", ["activite", "khloe"]),
    ("50-collection", ["collection"]), ("51-montures-sans-chance", ["collection", "montures", "--sans-chance", "--manquants"]),
    ("52-hauts-faits", ["hauts-faits"]), ("53-exploration", ["exploration"]), ("54-peche", ["peche"]),
    ("55-mage-bleu", ["mage-bleu"]), ("56-triple-triade", ["triple-triade"]),
    ("60-allies", ["allies"]), ("61-compagnie", ["compagnie"]), ("62-chocobo", ["chocobo"]), ("63-compagnons", ["compagnons"]),
    ("64-mirage", ["mirage"]), ("65-reliques", ["reliques"]), ("66-inventaire", ["inventaire", "Minerai de cuivre"]), ("67-ventes", ["ventes"]),
    ("70-eureka", ["eureka"]), ("71-bozja", ["bozja"]), ("72-croissant", ["croissant"]), ("73-ile", ["ile"]),
    ("74-cosmique", ["cosmique"]), ("75-evenements", ["evenements"]), ("76-logement", ["logement"]),
    ("77-equipement", ["equipement"]), ("78-monnaie-poetique", ["monnaie", "Mémoquartz allagois poétique"]),
    ("79-autour-ici", ["autour", "ici"]), ("84-mission", ["mission", "Sastasha"]), ("85-chasse-liste", ["chasse", "--liste"]),
    ("86-objet-arme", ["objet", "40090"]),
    ("80-historique", ["historique"]), ("81-progression", ["progression"]), ("82-suivi", ["suivi"]), ("83-alertes", ["alertes"]),
]
MAP_COMMANDS: list[tuple[str, list[str]]] = [
    ("90-chasse-carte", ["chasse"]), ("91-carte-objet", ["carte", "objet", "Minerai de cuivre"]),
    ("92-exploration-carte", ["exploration", "--carte"]), ("93-carte-efface", ["carte", "efface"]),
]


def main() -> int:
    paths.setup_console()
    out = Path.cwd() / "resultats-tests" / time.strftime("%Y-%m-%d_%H-%M-%S")
    out.mkdir(parents=True)
    guide = [sys.executable, str(ROOT / "ffxiv-guide")]
    plan = COMMANDS + ([] if "--sans-carte" in sys.argv else MAP_COMMANDS)
    summary = []
    print(f"Tests en jeu · dossier {out}")
    for name, args in plan:
        start = time.monotonic()
        result = subprocess.run([*guide, "--json", *args], capture_output=True, timeout=180,
                                env={**os.environ, "PYTHONUTF8": "1"})
        took = time.monotonic() - start
        text = result.stdout.decode("utf-8", "replace")
        try:
            data = json.loads(text)
            lines, ok = data.get("lines", []), bool(data.get("ok"))
        except ValueError:
            data, lines, ok = None, [result.stderr.decode("utf-8", "replace")], False
        (out / f"{name}.txt").write_text("\n".join(lines) + f"\n\n--- ffxiv-guide {' '.join(args)} · code {result.returncode} · {took:.2f} s\n",
                                         encoding="utf-8")
        if data is not None:
            (out / f"{name}.json").write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
        summary.append({"test": name, "commande": args, "ok": ok, "code": result.returncode, "secondes": round(took, 2),
                        "premiere_ligne": lines[0] if lines else ""})
        print(f"{name:<28} {'ok ' if ok else 'ERR'} {took:6.2f} s  {(lines[0] if lines else '')[:70]}")
        if name.startswith("9"):
            time.sleep(6)  # time to look at the map in game
    (out / "00-resume.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
    failed = [entry["test"] for entry in summary if not entry["ok"]]
    print(f"Terminé : {len(summary) - len(failed)}/{len(summary)} réponses ok. Échecs : {', '.join(failed) or 'aucun'}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
