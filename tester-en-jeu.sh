#!/usr/bin/env bash
# Runs every guide command against the live game and saves each answer as a .txt file,
# so the results can be analysed afterwards. The game must be running with a character logged in.
#
# Usage: ./tester-en-jeu.sh            (results in ./resultats-tests/<date>/)

set -u
here="$(cd "$(dirname "$0")" && pwd)"
guide="$here/ffxiv-guide"
out="$here/resultats-tests/$(date +%Y-%m-%d_%H-%M-%S)"
mkdir -p "$out"

run() {
    # $1 = file name, then the guide arguments
    local name="$1"; shift
    local start end code
    start=$(date +%s.%N)
    "$guide" "$@" > "$out/$name.txt" 2>&1
    code=$?
    end=$(date +%s.%N)
    local took
    took=$(awk -v a="$start" -v b="$end" 'BEGIN { printf "%.2f", b - a }')
    printf '\n--- commande : ffxiv-guide %s\n--- code de sortie : %s · durée : %s s\n' "$*" "$code" "$took" >> "$out/$name.txt"
    printf '%-28s code %s · %s s\n' "$name" "$code" "$took" | tee -a "$out/00-resume.txt"
}

echo "Tests en jeu · $(date)" | tee "$out/00-resume.txt"
echo "Dossier : $out" | tee -a "$out/00-resume.txt"

# Base: the plugin answers and sees the character.
run 01-journal              journal
run 02-zone-ici             zone
run 03-zone-toutes          zone toutes
run 04-zone-toutes-bleues   zone toutes --bleues
run 05-zone-rouges          zone --rouges
run 06-vol                  vol
run 07-vol-ici              vol ici
run 08-quete-hawthorne      quete 65757
run 09-quete-hast           quete 65716
run 10-quete-zodiaque       quete 66971
run 11-suite-hildibrand     suite Hildibrand
run 12-objet-cuivre         objet "Minerai de cuivre"
run 13-objectif-tresor      objectif "cartes au trésor 70"
run 14-butin-sastasha       butin Sastasha

# New commands.
run 20-vente                vente
run 21-vente-5000           vente --min 5000
run 22-transfo              transfo
run 23-transfo-cuivre       transfo "Minerai de cuivre"
run 24-chasse               chasse

# Activity tracker.
run 25-quotidien            quotidien
run 26-hebdo                hebdo
run 27-priorites            priorites
run 28-reset                reset
run 29a-farm                farm
run 29b-endgame             endgame
run 29c-gils                gils
run 29d-monnaies            monnaies
run 29e-activite-khloe      activite khloe

# Map: each command replaces the previous markers. A pause lets you look at the map in game.
run 30-carte-quete          carte quete 65757
sleep 8
run 31-carte-objet          carte objet "Minerai de cuivre"
sleep 8
run 32-carte-vents          carte vents ici
sleep 8
run 33-carte-chasse         carte chasse
sleep 8
run 34-carte-efface         carte efface

# Same commands with --json, to check the raw answers.
run 40-json-vente           --json vente
run 41-json-chasse          --json chasse
run 42-json-quotidien       --json quotidien

# Plugin messages from the Dalamud log (errors, warnings).
log="$HOME/.xlcore/dalamud.log"
[ -f "$log" ] || log="$(ls -t "$HOME"/.xlcore/logs/dalamud*.log 2>/dev/null | head -1)"
if [ -n "${log:-}" ] && [ -f "$log" ]; then
    grep -i "GuideFFXIVTerminal\|Guide FFXIV" "$log" | tail -200 > "$out/50-journal-dalamud.txt"
    echo "Journal Dalamud copié depuis $log" | tee -a "$out/00-resume.txt"
else
    echo "Journal Dalamud introuvable dans ~/.xlcore" | tee -a "$out/00-resume.txt"
fi

# CPU usage of the game right now.
ps -eo pid,pcpu,pmem,etime,comm --sort=-pcpu | grep -i "ffxiv\|dalamud" | head -5 > "$out/51-cpu.txt"

echo "Terminé. Dis à Claude : les tests sont dans $out" | tee -a "$out/00-resume.txt"
