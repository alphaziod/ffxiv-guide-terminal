# Guide FFXIV Terminal — code overview

Plain-English map of the code, for anyone who wants to read or change it.
Player-facing text (terminal output, in-game map titles) is French on purpose; code, comments
and this file are English.

## How a command travels

```
terminal                         plugin (inside the game)
────────                         ────────────────────────
ffxiv-guide vente
  │ writes requests/<id>.json ─▶ TerminalBridge.Poll        (background thread, low priority)
  │                                │
  │                                ├─ LiveCharacter snapshot  (game thread, a few ms)
  │                                └─ Guide.Run(request)       (background thread)
  │                                     └─ TradeGuide / ZoneGuide / MapGuide / …
  │ reads replies/<id>.json  ◀── TerminalBridge writes the answer
  ▼
prints the French lines
```

* The terminal side is a single Python script, `ffxiv-guide`. It only validates arguments,
  writes one JSON request and waits for the reply. Timeout: 45 s, 90 s for market commands.
* The plugin never draws a window. Its only action in the game is `carte`, which places markers
  on the map and opens it.

## Files

| File | Role |
| --- | --- |
| `Plugin/Plugin.cs` | Dalamud entry point. Starts the listener thread, answers each request. |
| `Plugin/TerminalBridge.cs` | File dialogue with the terminal. Never answers the same request twice. |
| `Plugin/Contracts.cs` | Request, reply, inventory stack, hunt bill, and `ICharacter`. |
| `Plugin/LiveCharacter.cs` | `ICharacter` built from game memory on the game thread. |
| `Plugin/Guide.cs` | Command dispatcher, plus `quete`, `suite`, `objet`, `objectif`, `journal`. |
| `Plugin/QuestAvailability.cs` | Accessible / blocked / to confirm / excluded, with the reasons. |
| `Plugin/QuestGraph.cs` | Prerequisite graph and text normalisation for searches. |
| `Plugin/ZoneGuide.cs` | `zone`: progress per zone, aetheryte, expansion and globally. |
| `Plugin/FlightGuide.cs` | `vol`: aether currents and flight quests. |
| `Plugin/LootGuide.cs` | `butin`: loot per boss and duty. |
| `Plugin/TradeGuide.cs` | `vente` and `transfo` presentation. |
| `Plugin/CraftPlanner.cs` | Profit and effort of each recipe that uses the player's items. |
| `Plugin/CraftIndex.cs` | Recipe lookups (by ingredient, by result). |
| `Plugin/Market.cs` | Universalis client: aggregated endpoint (100 ids per call, 30 min cache), weekly tax rates, one retry on HTTP 429. |
| `Plugin/HuntGuide.cs` | `chasse`: mark bill targets and their possible positions. |
| `Plugin/HuntSpawns.cs` | B/A/S spawn points per zone, from `Plugin/Data/HuntSpawnPoints.json` (HuntHelper, MIT). |
| `Plugin/MapGuide.cs` | `carte`: builds the list of points for a quest, item, currents or hunt. |
| `Plugin/GameMap.cs` | Draws those points on the game map (flag + up to 12 temporary markers). |
| `Plugin/MapIcons.cs` | Icon ids used for the markers. |
| `Plugin/GameCatalog.cs` | French game sheets and shared lazily built indexes. |
| `Plugin/SourceIndex.cs` | Vendors, gathering points, fishing spots and rewards per item. |
| `Plugin/SupplementalCatalog.cs` | Allagan Tools community tables, read as data from its DLL. |

## Activity tracker (`Plugin/Activities/`)

* `ResetClock` — reset periods in UTC (daily 15:00, Grand Company 20:00, weekly Tuesday 08:00,
  Fashion Report window, Jumbo Cactpot draw by region) and local display through `TimeZoneInfo`
  (the terminal sends its IANA zone, so DST is handled).
* `ActivitySnapshot` — what the game exposes (roulettes, allowances, Wondrous Tails, timers,
  retainers, currencies, duties). Read on the game thread by `ActivityReader`; every part is
  optional and stays null when unreadable.
* `ActivityCatalog` — the activity list: one entry per duty roulette from the `ContentRoulette`
  sheet, plus fixed activities, each with an optional detector.
* `ActivityLog` — manual marks (`activite NOM fait`) per anonymous character key, in
  `activites.json`. A mark only counts for the current reset period.
* `ActivityGuide` — the commands. `Resolve` checks the unlock first (a closed unlock makes the
  activity "pas encore disponible", never a priority), then combines detection and notes: a
  detected value wins over a contradicting note, and nothing is "done" without evidence.
  Repeatable activities (no cap) are never "done".
* Roulette unlocks are data-driven: the duties of each roulette come from the
  `ContentFinderCondition` roulette columns; `ContentRouletteOpenRule.HasDutyRequirements` means
  every duty must be unlocked; the mentor roulette reads the mentor status.
* `Locator` — NPC, zone, coordinates, nearest aetheryte and aethernet shard for a quest or an NPC.
* `EconomyGuide` / `ExchangeIndex` — every currency → item exchange (SpecialShop, Grand Company
  seals), priced on Universalis, net of tax, limited to about a week of sales. Gil-per-hour
  figures always print their hypothesis.

## Rules the code follows

* **Game memory is read on the game thread only**, once per request, in `LiveCharacter`.
  Everything else runs on the low-priority listener thread.
* **Heavy indexes are built once** (first command that needs them) and reused.
* **One `Guide` per request.** Per-request caches (quest states) never leak into the next request.
* **Native game functions are only called after checking their address** was resolved for the
  running game version (`AgentMap.Addresses.*.Value != 0`).
* **Text from linked rows**: a `RowRef` coming from a sheet without text (Recipe, MobHuntOrder…)
  resolves in English. Always re-read the row from the French sheet (`data.Sheet<T>()`) before
  showing its name.
* **Coordinates**: `Level` and `ExportedGatheringPoint` are world positions; `FishingSpot` and
  `MapMarker` are pixels on the 2048 × 2048 map texture; Allagan Tools' `MobSpawn` is in-game map
  coordinates. `GameCatalog` converts all of them to world positions for the map.
* **Quest exclusions are data-driven** (`QuestAvailability.Unreachable`), never per-character lists:
  - a choice already made (`QuestLock`);
  - a city opening of another starting class or city (`StarterQuest`: ManXxx001–004; the completed
    one gives the starting class and city);
  - each class has two unlock paths (`Quest.ClassJobUnlock` shared by several quests). The starting
    path asks to already be the class (ClsXxx000, `RequiresBeing`); the "join later" path is open to
    all classes (ClsXxx999 → 998 → 100 → 997). The path that does not match the starting class is
    excluded with everything that follows it;
  - an unlock variant of a class already owned (`IUnlockState.IsClassJobUnlocked`): excluded, but it
    *counts as done* for the quests that follow it (`Satisfied`), so later class quests stay open;
  - a quest inherits the exclusion of a required prerequisite, or of all its alternatives.

## Third-party data

* `Plugin/Data/HuntSpawnPoints.json` comes from HuntHelper by imaginary-png (MIT licence, kept next to it).
* Allagan Tools' tables (LuminaSupplemental, GPLv3) are **not** shipped: the plugin reads them at run time
  from the user's own Allagan Tools installation, as data, without loading its code.
* Prices come from the public Universalis API at run time.

## Tests

```bash
dalamud_dir="$HOME/.xlcore/dalamud/Hooks/15.0.4.1"
python3 -m unittest discover -s tests -v                                   # terminal script
dotnet run --project tests/offline -p:DalamudPath="$dalamud_dir" -- /path/to/game/sqpack [LuminaSupplemental.Excel.dll]
dotnet run --project tests/probe -p:DalamudPath="$dalamud_dir" -- /path/to/game/sqpack sweep   # every quest, zone, sample of items
dotnet run --project tests/probe -p:DalamudPath="$dalamud_dir" -- /path/to/game/sqpack bench   # time per command
```

`tests/offline` runs every command against the real game files with a simulated character.
`tests/probe` is an exploration tool: `quest ID`, `item NAME`, `gather ID`, `fish ID`,
`recipes ID`, `hunttypes`, `symbols`, `iconsheet out.png ID…`, `guide MODE QUERY`.
A character can be described in JSON and passed with `PROBE_CHAR=file.json`.

## Terminal side (`terminal/guide_ffxiv/`)

| File | Role |
| --- | --- |
| `commands.py` | **Single registry**: every command, its arguments and options (used by the CLI parser, help, forms, autocompletion), the cockpit views, the player spaces and their tabs, and the actions offered on a fiche (`FICHE_ACTIONS`). Add a command here, nowhere else. |
| `cli.py` | `ffxiv-guide`: parses with the registry, writes one request file, waits for the reply. JSON on stdout with `--json`. Read-only mode for Claude (`FFXIV_GUIDE_ASSISTANT_READ_ONLY`). |
| `tui.py` | `ask_guide` (runs `ffxiv-guide --json` and returns a `Reply` with `lines`, `data`, `argv`), intents for sentences, Claude, one-shot `ff14 TEXT`. |
| `cockpit_data.py` | Text and JSON → sections/rows for answers without a dedicated view (also parses old plugins' text). |
| `views.py` | **One presenter per kind of data** (checklist, points, flight, zone, journal, fiches, generic tables). Returns tables of rows with their details and actions. No widget code. |
| `cockpit.py` | The Textual app: layout, navigation (back/forward with state, space memory), dashboard, drawer, search palette, settings, global marker clear. Paints what `views.py` returns. |
| `cockpit_widgets.py` | Prompt with history, command form (built from the registry), confirmation dialog, table. |
| `search.py` | Universal search: registry views, favourites, and the plugin's static name index (`cache construire`). |
| `paths.py`, `diagnostic.py`, `veille.py` | Folders per OS, plugin discovery, stale-DLL detection, notifications. |

Cockpit rules (they prevent the crashes seen in the first redesign):

* Widgets are created once in `compose` and only **updated**; dynamic lists are `OptionList`s whose options are replaced. Never mount a widget with an `id` at run time.
* Query widgets through `find()` (main screen), not `App.query_one`, which searches the dialog on top.
* Never name a method like a Textual one (`run_action`, `refresh`…): bindings call them.
* Timers and workers check `alive` and stop on unmount.
* Tests: `tests/test_cockpit_journeys.py` drives real player journeys on fixtures captured from the game data (`tests/fixtures/`, refreshed with `tests/probe … guide MODE QUERY` and `PROBE_REPLY_JSON=file`).
