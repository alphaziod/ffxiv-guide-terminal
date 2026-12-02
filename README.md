# Guide FFXIV Terminal

**English** · [Français](README.fr.md)

A **read-only** assistant for **Final Fantasy XIV**, used from a terminal on **Windows** or **Linux**.
A [Dalamud](https://github.com/goatcorp/Dalamud) plugin (API 15) reads your character's state in the game; two
commands answer in the terminal:

* `ff14`: a companion app in the terminal with a dashboard, game spaces, linked sheets, a universal search and a
  "Clear markers" button. It also accepts commands and free questions;
* `ffxiv-guide`: the same thing as a command line, with `--json` for scripts and AI assistants.

The guide does not play for you: it only reads and explains (only the `carte` command places markers on the game
map). Answers come in **French, English, German or Japanese** (the four Party Finder languages), with quest, item and
zone names in the same language; command names stay in French. Choose with `--langue en`, the `FFXIV_GUIDE_LANG`
variable, or Settings → Language in `ff14` (default: your system language, else English).

## What it does

| Area | Commands |
| --- | --- |
| Quests and unlocks | `zone`, `quete`, `suite`, `journal`, `vol`, `objectif`, `contenus` |
| Activities | `quotidien`, `hebdo`, `priorites`, `reset`, `farm`, `endgame`, `activite` |
| Collections | `collection [montures\|mini-familiers\|emotes\|coiffures\|orchestrions\|cartes\|accessoires\|lunettes\|bardes\|souvenirs]` with `--manquants`, `--sans-chance`, `--facile`; `hauts-faits`, `exploration`, `peche`, `mage-bleu`, `triple-triade` |
| Character | `perso`, `allies`, `compagnie`, `chocobo`, `compagnons`, `mirage`, `reliques`, `inventaire` |
| Special content | `eureka`, `bozja`, `croissant`, `ile`, `cosmique`, `evenements`, `logement` |
| Zones and duties | `autour [ZONE\|ici]` (what is left in a zone, by category), `mission NAME` (size, reinforcements, unlock, rewards) |
| Game news | `actualites` (official Lodestone: events, maintenance, letters from the producer, world status; works without the game) |
| Economy (Universalis) | `vente`, `transfo`, `prix`, `liquidite`, `arbitrage`, `investissement`, `vendeur`, `ventes`, `farm gils`, `economie`, `gils`, `monnaies` |
| Tracking | `historique`, `progression [aujourd'hui\|semaine\|mois]`, `suivi` (goals), `alertes`, `ff14 --veille` (notifications) |
| Game map | `chasse`, `carte quete\|objet\|vents\|zone\|efface` (`carte zone "Solution Neuf" 22.3 16.7`), `exploration --carte`, `peche --carte` |

Every value says where it comes from: **detected** (read in the game), **computed**, **estimated** (with the
assumption), **manual**, **cached** (with the date it was read) or **not read** (with how to make it readable).
Full user guide: [docs/USAGE.md](docs/USAGE.md).

## Requirements

| What | Required? | Why |
|---|---|---|
| [XIVLauncher](https://goatcorp.github.io/) with [Dalamud](https://github.com/goatcorp/Dalamud) (API 15) | **Required** | The plugin reads your character's state in game. |
| Python 3.10+ (`uv` or `pipx` recommended) | Only without the executables | To install `ff14` and `ffxiv-guide` from source. The release executables do not need it. |
| [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) | Optional | For the `butin` command (loot per boss and per duty): its tables are read when it is installed; nothing is bundled. |

## Install

### 1. The plugin (Windows and Linux)

1. In game: `/xlsettings` → **Experimental** → **Custom Plugin Repositories**, add
   `https://raw.githubusercontent.com/alphaziod/ffxiv-guide-terminal/main/repo.json`, tick it, save.
2. `/xlplugins` → search **Guide FFXIV Terminal** → install.

### 2. The `ff14` and `ffxiv-guide` commands

**Windows** (CMD, PowerShell 5.1 or 7, Windows Terminal), either:

* the portable archive `ffxiv-guide-windows-x64.zip` from the [latest release](https://github.com/alphaziod/ffxiv-guide-terminal/releases/latest):
  unzip it, then run `ff14.exe` (no dependency);
* or with Python 3.10+: download the repository, then
  `powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -AddToPath` (installs for your account only, no admin
  rights; `-Uninstall` to remove).

**Linux** (bash, zsh, fish…), either:

* the portable archive `ffxiv-guide-linux-x64.tar.gz` from the latest release;
* or `sh scripts/install.sh` from the repository (uses `uv`, `pipx` or a private environment; no root;
  `--uninstall` to remove). Python 3.10+ required.

To update, run the installer again (or replace the archive). Settings, goals and history are kept.

### 3. Try it

```text
ff14                       # the app
ff14 priorites             # a direct answer
ffxiv-guide --json hebdo   # structured output
ff14 --veille              # notifications (retainers, caps, resets, goals)
```

### The `ff14` app

Made for a second screen while you play:

* **Top bar**: connection, character, job, zone; **⌕ Search** (Ctrl+K); **✕ Markers**, always visible, clears in
  one click the markers the guide placed on the game map (key **F8**, configurable). The success message only appears
  once the plugin has confirmed; a disconnected plugin gives a clear message and sends nothing.
* **Home**: deadlines with countdowns, daily and weekly activities (progress bar and what is left), alerts, goals,
  quests in progress, flying in the current zone, favourites and recent pages. Everything refreshes by itself (every
  3 minutes by default); each card opens its view.
* **Spaces** (left rail): Activities, Farm, Quests, Combat, Economy, Collections, Character, Special, Tracking, Settings.
  Each space has its tabs (**Alt+1…9**) and reopens the page you left there.
* **Tailored views**: an activity checklist (what to do first, locked items last, deadlines such as "in 2 h 10"),
  flying by expansion with progress per zone, aether currents and flying quests of a zone, quests of a zone, journal,
  marked points (name, zone, coordinates; count checked against the plugin's answer), quest and item sheets with their
  links (prerequisites, required items, vendors, prices…), sortable and filterable tables for the rest.
* **Enter** on a row opens its panel (details and actions); **Enter** again runs the main action; **Tab** reaches the
  other actions (mark, copy coordinates, mark an activity done…); **Esc** closes the panel. **Alt+← / Alt+→** go back
  or forward with the filter, sort, row and scroll position.
* **Universal search** (Ctrl+K): commands, favourites and, after `cache construire`, every game name in French,
  English, German and Japanese (quests, items, duties, mounts, minions, orchestrion rolls, achievements, places…),
  tolerant of typos and missing accents. Without the index, it offers to search the text as a quest or an item.
* The bottom bar always accepts a command (`quete Hawthorne`, `vente --min 5000`) or a question.
* **Settings**: accent colour, density, marker key, refresh rate, free questions (ChatGPT or Claude prompt).
* Small window: the rail shrinks to icons then folds away (**Ctrl+B**); secondary columns disappear before names are
  cut.

Only actions that are hard to undo ask for confirmation (rebuilding the cache, removing a goal or a note). Favourites
are in `favoris-tui.json` and settings in `config.json` (settings folder). Offline, the cockpit shows the answers
already seen during the session again, and says so.

The terminal finds the plugin folder by itself (XIVLauncher on Windows, XIVLauncher.Core, Flatpak, Steam/Proton,
XIV on Mac). For another location: the `FFXIV_GUIDE_DIR` variable, or `"bridge"` in the settings file
(`%APPDATA%\ffxiv-guide\config.json` on Windows, `~/.config/ffxiv-guide/config.json` on Linux).

## Several characters, worlds and regions

* Each character has its own goals, history, caches and notes, stored under an anonymous key (a hash of the character
  id, never its name). Switching characters mixes nothing.
* Home world, current world (travel), data center and region are detected; the economy searches your world, data
  center and region, whichever they are (Europe, North America, Japan, Oceania).
* `perso` also shows the client language and version.

## Privacy

* Character data stays on your machine: the terminal and the plugin talk through local files.
* Only item or world ids are sent to the public services used for prices (Universalis) and housing (PaissaDB). Never a
  character name.
* Free questions in `ff14` (and anything the guide cannot answer) give by default a **prompt to paste into ChatGPT**:
  the question, job, zone, home world and the useful guide data (sheet of the item mentioned, prices, open page). It is
  copied to the clipboard; **nothing is sent** by `ff14`. Settings → "Free questions with Claude" (or
  `"assistant": "claude"` in config.json) uses [Claude Code](https://claude.com/claude-code) instead, if installed.

## Development

Maintainers: read [AGENTS.md](AGENTS.md) first (architecture, rules, release).

Requirements: .NET 10 SDK, Python 3.10+, the Dalamud DLLs.

```bash
dalamud_dir=/path/to/dalamud/Hooks/<version>              # or the dalamud-distrib archive
dotnet build Plugin/GuideFFXIVTerminal.csproj -c Release -p:DalamudPath="$dalamud_dir"
python3 -m unittest discover -s tests                     # terminal
dotnet run --project tests/offline -c Release -p:DalamudPath="$dalamud_dir" -- "/path/to/game/sqpack"
python3 scripts/tester_en_jeu.py                          # game running: every command → resultats-tests/
python3 scripts/check_privacy.py                          # before every push
```

Code map: [ARCHITECTURE.md](ARCHITECTURE.md). Writing a command: [docs/MODULES.md](docs/MODULES.md).
GitHub CI builds the plugin, tests the terminal on Linux, Windows and macOS (bash, zsh, fish, CMD, PowerShell 5.1 and 7)
and rejects any file containing a personal path or data. A `vX.Y.Z` tag publishes a release with the archives,
executables and checksums.

## Known limits

* Some data can only be read at certain times: retainer inventories (after opening them), glamour dresser and armoire
  (after opening), special content (inside the zone), achievements (window opened once). The guide then keeps a dated
  cache and says so.
* The client contains neither event end dates nor fishing time and weather windows: the guide does not invent them.
* Universalis prices come from players' uploads: a listing without recent sales is never recommended.
* Command names and their keywords stay in French in every language.

## Credits and third-party data

* [Dalamud](https://github.com/goatcorp/Dalamud), [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs), [Lumina](https://github.com/NotAdam/Lumina).
* Hunt mark spawn points: [HuntHelper](https://github.com/imaginary-png/HuntHelper), MIT (`Plugin/Data/HuntSpawnPoints.LICENSE`).
* [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) tables (LuminaSupplemental, GPLv3) read at run time if Allagan Tools is installed; not included.
* Prices: [Universalis](https://universalis.app). Housing: [PaissaDB](https://zhu.codes/paissa).

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. Unofficial project, not affiliated with Square Enix.
