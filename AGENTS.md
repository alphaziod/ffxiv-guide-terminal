# AGENTS.md — maintenance guide

For anyone (human or coding agent) changing this repository. Read this first, then `ARCHITECTURE.md`
(code map, data-handling rules, cockpit rules), which this file does not duplicate.

## 1. What the project is

A **read-only** assistant for Final Fantasy XIV, in two halves:

* **Plugin** (`Plugin/`, C#, .NET 10, Dalamud API level 15): reads the character state from game memory and
  answers requests. It never draws a window.
* **Terminal** (`terminal/guide_ffxiv/`, Python >= 3.10, `rich` + `textual`): two commands, `ffxiv-guide` (CLI,
  `--json`) and `ff14` (Textual cockpit app, also one-shot `ff14 TEXT`). Entry points are in `terminal/pyproject.toml`.

How they talk: **files, not sockets**. The terminal writes `requests/<id>.json`; the plugin's low-priority listener
thread (`Plugin/TerminalBridge.cs`) answers with `replies/<id>.json`. Request type: `GuideRequest` in
`Plugin/Contracts.cs`; answer: `GuideReply(Ok, Lines)` plus optional structured `Data` (shown by `--json`).
The base folder is resolved by `terminal/guide_ffxiv/paths.py` (override with `FFXIV_GUIDE_DIR`).
Timeouts and the full flow diagram: `ARCHITECTURE.md`.

## 2. Repo map

* `Plugin/` — plugin sources; `Plugin/GuideFFXIVTerminal.json` is the Dalamud manifest; `Plugin/Locales/{en,de,ja}.json`;
  `Plugin/Data/` bundled data; `Plugin/Activities/`, `Plugin/Modules/` command groups.
* `terminal/guide_ffxiv/` — `commands.py` (single registry), `cli.py`, `tui.py`, `views.py`, `cockpit*.py`, `search.py`,
  `i18n.py`, `diagnostic.py`, `paths.py`, `locales/{en,de,ja}.json`.
* `terminal/entry_cli.py`, `entry_tui.py` — PyInstaller entry points (release executables).
* `tests/` — Python tests (`test_*.py`, `fixtures/`, `cockpit_fake.py`); `tests/offline` (C#, runs commands against
  real game files with a simulated character); `tests/probe` (C# exploration/bench tool).
* `scripts/` — `check_privacy.py`, `install.sh`, `install.ps1`, `tester_en_jeu.py` (`tester-en-jeu.sh` at the root is a
  shortcut for it; it runs every command against the running game and saves answers under `resultats-tests/`, git-ignored).
* `repo.json` — Dalamud custom-repository manifest. `docs/` — user docs (French), `README.md` / `README.en.md`.
* `.github/workflows/ci.yml`, `release.yml`.

## 3. Build, test, run

CI (`.github/workflows/ci.yml`, on every push and PR) does exactly:

```bash
python3 scripts/check_privacy.py
dotnet build Plugin/GuideFFXIVTerminal.csproj -c Release -p:DalamudPath="$HOME/dalamud"
dotnet run --project tests/offline -c Release -p:DalamudPath="$HOME/dalamud"   # quest-graph tests only, no game files
python -m pip install ./terminal
python -m unittest discover -s tests -v            # Ubuntu/Windows/macOS x Python 3.10 and 3.13, PYTHONUTF8=1
ffxiv-guide --help; ffxiv-guide collection --help
```

* `DalamudPath` is a folder of Dalamud reference assemblies (CI downloads `dalamud-distrib/latest.zip`; locally
  `ARCHITECTURE.md` uses `~/.xlcore/dalamud/Hooks/<version>`).
* The full offline suite and `tests/probe` need the game's `sqpack` folder, which cannot be shipped: run them locally
  (commands in `ARCHITECTURE.md`, "Tests").
* Python tests default `FFXIV_GUIDE_LANG` to `fr` (`os.environ.setdefault`) because they assert French texts. Note: I
  found no English-locale run in `ci.yml`; the language-detection tests are in `tests/test_i18n.py`. Run the suite with
  and without `FFXIV_GUIDE_LANG` set when touching i18n.
* CI also exercises the installers (`scripts/install.sh` in bash/zsh/fish, `scripts/install.ps1` in PowerShell 5.1/7/CMD).
* Install the terminal locally with `sh scripts/install.sh` (it runs `uv tool install --force --reinstall <terminal dir>`,
  falling back to `pipx`, then a private venv). Equivalent by hand: `uv tool install ./terminal`.
* Real-game check: `./tester-en-jeu.sh [--sans-carte]` (game running, character logged in, plugin enabled).

### Release

1. Make the versions agree: `Plugin/GuideFFXIVTerminal.json` and `repo.json` (`AssemblyVersion`, 4 parts, e.g.
   `1.0.0.0`), `<Version>` in `Plugin/GuideFFXIVTerminal.csproj`, and `version` in `terminal/pyproject.toml`.
2. Push a tag `vX.Y.Z`. `release.yml` runs the privacy check, **fails if `AssemblyVersion` in the plugin JSON and
   `repo.json` is not `X.Y.Z.0`**, builds `GuideFFXIVTerminal.zip` (DLL + JSON), PyInstaller executables
   (`ffxiv-guide`, `ff14`; Windows and Linux), the Python package, `SHA256SUMS.txt`, and publishes the GitHub release.
3. `repo.json` points to `releases/latest/download/GuideFFXIVTerminal.zip`: nothing else to update there.

## 4. Hard rules

* **Read-only toward the game.** The plugin reads game memory (on the game thread only, in `LiveCharacter`) and
  sends nothing to the servers. Its only game-side actions are: `carte` (flag + up to 12 temporary map markers,
  `GameMap.cs`, refused in a duty/zone change/cutscene) and the cosmetic inventory tint of `nettoyage`
  (`InventoryHighlighter.cs`, UI only). Native functions are called only after their address is verified
  (`ARCHITECTURE.md`). Do not add anything that plays, clicks, trades or sends.
* **Privacy.** `python3 scripts/check_privacy.py` must pass before every push (CI and the release job run it).
  It fails on home paths (Linux/macOS/Windows/Wine), mount points, e-mail addresses, and any word listed in the local,
  git-ignored `.prive` file (one per line: character name, home world, user name...). Never commit character names,
  home worlds, personal paths or e-mails — also not in tests, fixtures or comments. Local `REPRISE-*.md` notes and
  `resultats-tests/` are working files, not part of the repository.
* **Commands with side effects are never replayed.** A refresh (F5), a timer or a reload after an action may only
  re-run the READ version of a command: `reload_argv()` in `terminal/guide_ffxiv/commands.py` maps an effectful argv
  to its state query, and `is_effect()` is true when it differs (plus `carte efface`). Add every new effectful command
  there (history: a farm start relaunched every 10 s). Free-text sentences and the assistant never trigger actions:
  see `FFXIV_GUIDE_ASSISTANT_READ_ONLY` in `cli.py`/`tui.py` and `tests/test_audit_rules.py`. `needs_confirmation()`
  covers destructive actions.
* **A feature is not finished with a CLI command.** It also needs: an entry in the registry (`COMMANDS`) and a tab in
  a `Space` of `SPACES` (`commands.py`); structured data in `GuideReply.Data` (plugin side); a dedicated presenter in
  `views.py` (`present()` dispatches; rows carry actions of kind `"open"`, `"map"`, `"note"`...); and a Python test of
  that view (see `tests/test_cockpit*.py` and `tests/fixtures/`). Add fiche buttons through `FICHE_ACTIONS`.
* **i18n.** Answers follow the request language (`fr`, `en`, `de`, `ja`; `Langue` in the request; `Loc.T` in the
  plugin, `_()` in `i18n.py` for the terminal). **The key is the French source text**; catalogues are
  `Plugin/Locales/*.json` (embedded) and `terminal/guide_ffxiv/locales/*.json`. `tests/test_i18n.py` requires every
  catalogue to have the same keys and the same `{placeholders}`. Command names stay French. Changing a French string
  changes its key: update all three catalogues in both places.
* **Dev plugin under Wine.** Dalamud does not auto-reload dev plugins under Wine (see `diagnostic.py`): after a new
  DLL, in game `/xlplugins` -> disable then re-enable Guide FFXIV Terminal. Never deploy or reload while the player is
  inside an instance/duty.
* **CI status.** Do not say "CI green" from a re-run or a guess; check the actual run for the commit. Tests that depend
  on time (timers, polling, bridge timeouts) use generous waits — do not tighten them.

## 5. Gotchas

* Text from linked rows (`RowRef` from Recipe, MobHuntOrder...) resolves in English; re-read the row from the French
  sheet before displaying (`ARCHITECTURE.md`).
* Coordinates come in several systems (world, 2048 px map texture, in-game); convert via `GameCatalog`.
* Quest exclusions are data-driven (`QuestAvailability.Unreachable`), never per-character lists.
* Cockpit: create widgets once in `compose` and only update them; query through `find()`, not `App.query_one`; never
  name a method like a Textual one (`run_action`, `refresh`); timers/workers must check `alive`.
* The plugin's `Guide` is created per request; per-request caches must not leak. Heavy indexes are built once, on the
  listener thread, never on the game thread (`Plugin.cs`).
* Allagan Tools data is read at run time from the user's install, never shipped (GPLv3); `Plugin/Data/HuntSpawnPoints.json`
  is MIT (HuntHelper), keep its licence beside it.
* Modules import with both package and flat fallbacks (`from .commands import ...` / `from commands import ...`) so the
  PyInstaller entry points work; keep both forms when adding imports to `cli.py`, `tui.py`, `cockpit.py`.
* Release tags need all version fields aligned or the workflow stops at "Versions match the tag".
* Player-facing text is French on purpose; code, comments and docs of the code are English.
