# Guide FFXIV Terminal — user guide

**English** · [Français](USAGE.fr.md)

A read-only assistant for Final Fantasy XIV. The Dalamud plugin reads your character in the game; the terminal app
`ff14` and the command `ffxiv-guide` show what you have done, what is left and what to do next. Installation is in the
[README](../README.md#install).

## 1. First steps

1. Start the game through XIVLauncher and log in a character. In `/xlplugins`, check that **Guide FFXIV Terminal** is enabled.
2. In a terminal, run `ffxiv-guide diagnostic`: it checks the plugin and every data source, and tells you what to do if something is missing.
3. Run `ff14` to open the app. Put it on a second screen while you play.
4. Optional, once: `ffxiv-guide cache construire` builds the search index (every game name in four languages).

After updating the plugin under Linux/Wine, the game keeps the old version until you **disable then re-enable** Guide
FFXIV Terminal in `/xlplugins`. `diagnostic` and `version` tell you when that is needed.

## 2. The `ff14` app

| Where | What you find |
|---|---|
| **Top bar** | Connection, character, job, zone; **⌕ Search**; **✕ Markers** (clears the markers the guide placed on the game map). |
| **Home** | Deadlines with countdowns, daily and weekly activities, alerts, goals, quests in progress, flying in the current zone, favourites and recent pages. Refreshes by itself (every 3 minutes by default). |
| **Spaces** (left rail) | Activities, Farm, Quests, Combat, Economy, Collections, Character, Special, Tracking, Settings. Each space has tabs and reopens the page you left. The full list is in [section 6](#6-command-reference). |
| **Bottom bar** | Always accepts a command (`quete Hawthorne`, `vente --min 5000`) or a question. |
| **Settings** | Language, accent colour, density, marker key, refresh rate, free questions. |

### Keys

| Key | Action |
|---|---|
| **Ctrl+K** | Universal search: commands, favourites and every game name (quests, items, duties, mounts…), tolerant of typos and missing accents |
| **Alt+1…9** | Tabs of the current space |
| **Enter** | Opens the panel of a row; **Enter** again runs its main action |
| **Tab** | Other actions of the panel (mark on the map, copy coordinates, mark an activity done…) |
| **Esc** | Closes the panel |
| **Alt+← / Alt+→** | Back / forward, with filter, sort, row and scroll position |
| **F8** | Clears the guide's markers on the game map (configurable) |
| **Ctrl+B** | Folds the left rail (small windows) |
| **F1** | Help |

Only actions that are hard to undo ask for confirmation (rebuilding the cache, removing a goal or a note). Offline, the
app shows again the answers already seen during the session, and says so.

## 3. Reading an answer

Every value says where it comes from:

* **detected** — read in the game;
* **computed** — derived from detected values;
* **estimated** — with the assumption used;
* **manual** — entered by you;
* **cached** — with the date it was read;
* **not read** — with how to make it readable.

Economy answers use [Universalis](https://universalis.app/) for your world, data center and region. Prices are kept
30 minutes, tax rates 6 hours.

## 4. What the guide does in the game

The guide never plays for you: it reads and explains. The only things it changes in the game are visual:

* **Map markers** — `carte` (and the "mark" actions of the app) place a flag and up to 12 temporary markers on the
  game map, then open it. Refused during a duty, a zone change or a cutscene. **✕ Markers** or **F8** clears them.
* **Highlights** — `nettoyage` and the farm mode tint items in your inventory and in the Grand Company expert delivery
  list. Nothing is moved, sold or discarded.

## 5. Farm mode

1. In `ff14`, open **⚑ Farm** and pick a farm (`farmdonjon` for duties and seals, `farmgils` for gil, with three
   choices per section: most profitable, simplest, in between).
2. **Start this farm** opens the right window in the game (duty finder, recipe, gathering log or map).
3. The game's server info bar shows the counter (e.g. "Seals +N"). Items to deliver or to sell are tinted red in
   the game: the plugin never delivers or sells, you click yourself.
4. `farmdonjon stop` ends it; `farmdonjon etat` shows where you are. A farm expires after 6 hours without activity or
   at the daily reset.

## 6. Command reference

Command names stay in French in every language. In the app, each line below is a tab; in a terminal, type
`ffxiv-guide COMMAND`. Add `--json` before the command for a structured answer (scripts, AI assistants):
`ffxiv-guide --json suite "Hildibrand"`.

### ✓ Activities

| Command | What it does | Options |
|---|---|---|
| `quotidien` | **Daily** — Status of the daily activities |  |
| `hebdo` | **Weekly** — Khloé, deliveries, tomestones and other activities |  |
| `priorites` | **Priorities** — Activities to favor right now | `--objectif gils/equipement/pgs/experience/montures/completion/deblocages` |
| `reset` | **Resets** — Next resets in local time |  |
| `actualites` | **FFXIV news** — Events, maintenance, producer letters and announcements from the official Lodestone | `--forcer` |
| `evenements [TEXT]` | **Events** — Seasonal events and collaborations |  |
| `farm` | **Unlimited farm** — Content without a reset |  |

### ⚑ Farm

| Command | What it does | Options |
|---|---|---|
| `farmdonjon [DUNGEON OR stop]` | **Dungeon farm** — Farms a dungeon's gear (e.g. Doma Castle) for the expert delivery: opens the duty, counts the seals obtained. farm DUNGEON · farm stop · farm etat |  |
| `farmgils [TEXT]` | **Gil farm** — Filtered gil methods. Alias: farm gils | `--sans-craft`, `--solo`, `--sans-luck`, `--desync` |

### ✦ Quests

| Command | What it does | Options |
|---|---|---|
| `autour ici` | **Around me** — What is left in a zone: quests, currents, vistas, FATEs, marks, vendors, content |  |
| `journal` | **Journal** — Quests currently accepted |  |
| `zone ici` | **Quests by zone** — Remaining quests and progress by zone or aetheryte |  |
| `zone toutes --bleues` | **Quests by zone** — Remaining quests and progress by zone or aetheryte |  |
| `zone ici --rouges` | **Quests by zone** — Remaining quests and progress by zone or aetheryte |  |
| `vol [ZONE]` | **Aether currents** — Flight unlocked, currents and missing quests |  |
| `exploration [ZONE OR EXPANSION]` | **Vistas** — Exploration log | `--manquants`, `--carte` |
| `contenus [TYPE]` | **Content to unlock** — Duties with the known conditions and locations |  |

### ⚔ Combat

| Command | What it does | Options |
|---|---|---|
| `chasse` | **Hunt targets** — Opens the game map on the remaining targets | `--liste` |
| `endgame` | **End game** — End-game content unlocked and completed |  |
| `contenus donjons` | **Content to unlock** — Duties with the known conditions and locations |  |
| `contenus defis` | **Content to unlock** — Duties with the known conditions and locations |  |
| `contenus raids` | **Content to unlock** — Duties with the known conditions and locations |  |
| `contenus donjons sans fond` | **Content to unlock** — Duties with the known conditions and locations |  |
| `reliques [JOB OR SERIES]` | **Relics** — Weapon progress and remaining steps |  |

### ¤ Economy

| Command | What it does | Options |
|---|---|---|
| `vente` | **To sell** — Inventory items that are profitable on Universalis | `--min GILS` |
| `nettoyage [ACTION]` | **Inventory cleanup** — Simulation: what to sell to NPCs, what to keep, slots freed and gil (nothing is sold) |  |
| `liste [ACTION]` | **Wanted items** — Your list of wanted items (ajoute, retire, vide), with the quantity wanted |  |
| `transfo [ITEM]` | **Transformations** — Profitable products and crafting difficulty |  |
| `gils` | **Gil** — Balance and guaranteed, market or luck-based leads |  |
| `monnaies [toutes]` | **Currencies** — Currencies and caps |  |
| `economie` | **Conversions** — Conversions, net gains and financial goal | `--objectif GILS` |
| `arbitrage [TEXT]` | **Arbitrage** — Items to buy elsewhere to resell on your world | `--budget GILS`, `--marge GILS` |
| `ventes [RETAINER]` | **Retainer listings** — Items for sale and competition |  |

### ◆ Collections

| Command | What it does | Options |
|---|---|---|
| `collection [TYPE OR NAME]` | **Collections** — Mounts, minions, outfits, emotes and other collections | `--manquants`, `--sans-chance`, `--facile`, `--solo`, `--obtenus` |
| `collection montures` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `collection mini-familiers` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `collection coiffures` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `collection emotes` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `collection orchestrions` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `collection titres` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `collection cadres` | **Collections** — Mounts, minions, outfits, emotes and other collections |  |
| `triple-triade [NAME]` | **Triple Triad** — Cards, opponents and tournaments | `--manquants` |
| `hauts-faits [FILTER]` | **Achievements** — Progress, nearly complete objectives and rewards | `--proches`, `--recompenses` |
| `mirage [NAME OR bahut]` | **Glamours** — Prism, dresser, plates and appearances | `--manquants` |

### ☺ Character

| Command | What it does | Options |
|---|---|---|
| `perso` | **Profile and jobs** — Job, zone, levels and progress of the character |  |
| `equipement` | **Equipped gear** — Item level per piece, materia, free slots and possible upgrades |  |
| `allies [SOCIETY]` | **Allied societies** — Ranks, reputation, quests and vendors |  |
| `compagnie [TEXT]` | **Grand Company** — Rank, promotion, seals and squadron |  |
| `chocobo [TEXT]` | **Chocobo** — Level, skills and barding |  |
| `compagnons [DUTY]` | **Duty companions** — Companions and allies of the Echo |  |
| `inventaire [ITEM]` | **Inventory and retainers** — Items in the spaces read, including opened retainers |  |

### ✧ Special

| Command | What it does | Options |
|---|---|---|
| `eureka [TEXT]` | **Eureka** — Elemental level, zones, currencies and relics |  |
| `bozja [TEXT]` | **Bozja** — Resistance, lost actions and currencies |  |
| `croissant [TEXT]` | **Occult Crescent** — Progress, phantom jobs and currencies |  |
| `ile [TEXT]` | **Island Sanctuary** — Rank, resources and unlocks |  |
| `cosmique [TEXT]` | **Cosmic Exploration** — Progress, missions and currencies |  |
| `mage-bleu [SPELL]` | **Blue Mage** — Learned and missing spells, and their sources | `--manquants` |
| `peche [FISH OR ZONE]` | **Fishing** — Fish, spots and fishing conditions | `--manquants`, `--carte` |
| `logement [WARD]` | **Housing** — Lottery, prices and conditions |  |

### ◷ Tracking

| Command | What it does | Options |
|---|---|---|
| `suivi [ACTION]` | **Tracked objectives** — View or edit the persistent objectives |  |
| `progression [PERIOD]` | **Progress report** — Changes since a snapshot |  |
| `historique [TEXT]` | **Character snapshots** — Saved progress snapshots |  |
| `alertes [TEXT]` | **Current alerts** — Retainers, caps and resets |  |

### ⚙ Settings

| Command | What it does | Options |
|---|---|---|
| `cache statut` | **Static cache** — Build, refresh, rebuild or cancel the cache |  |
| `diagnostic` | **Diagnostic** — Checks the plugin and the availability of the sources |  |
| `perf` | **In-game performance** — Measures FPS, the time each command takes during play, and memory (perf --debut, then perf) | `--debut` |
| `version` | **Versions** — Versions of the terminal, the plugin and the game |  |

### Other commands (terminal or search)

| Command | What it does | Options |
|---|---|---|
| `activite NAME` | **Activity page** — View or note an activity | `--fait`, `--annule`, `--plus-un` |
| `butin BOSS OR DUTY` | **Duty loot** — Items by boss and availability when unsynced | `--mission NAME` |
| `carte [NAME]` | **Game map** — Places or removes the Guide FFXIV markers |  |
| `gainfarm [ACTION]` | **Farm tracking** — Tracks the gil earned during a farm (demarre, arrete); shown on the Gil farm page |  |
| `investissement BUDGET` | **Investment** — Items to resell according to a budget |  |
| `liquidite ITEM` | **Liquidity** — Frequency and stability of sales | `--hq` |
| `mission NAME OR ID` | **Duty page** — Party size, support, unlock, rewards, roulettes and restrictions of a duty |  |
| `monnaie NAME OR ID` | **Currency page** — Balance, cap, vendors and items exchangeable for a currency |  |
| `objectif NAME` | **Unlock search** — Reach a piece of content or obtain a reward |  |
| `objet NAME OR ID` | **Item page** — Inventory and sources of an item |  |
| `prix ITEM` | **Price by world** — Universalis readings by world | `--hq` |
| `quete NAME OR ID` | **Quest page** — Status, location and prerequisites of a quest |  |
| `suite NAME` | **Quest series** — Progress of a sequence or category |  |
| `vendeur ITEM` | **NPC vendors** — Prices and selling points at NPCs |  |

## 7. Languages

Answers come in **French, English, German or Japanese**, with quest, item and zone names in the same language.
Choose with `--langue en`, the `FFXIV_GUIDE_LANG` variable, or Settings → Language in `ff14`. Default: the system
language, otherwise English.

## 8. Several characters

Each character has its own goals, history, caches and notes, stored under an anonymous key (never its name). Home
world, current world, data center and region are detected; switching characters mixes nothing.

## 9. Troubleshooting

| Symptom | What to do |
|---|---|
| "No sign of life" from the plugin | Start the game, log in, enable Guide FFXIV Terminal in `/xlplugins`. |
| The game still uses an old version | `/xlplugins` → disable then re-enable Guide FFXIV Terminal. |
| The terminal does not find the plugin | Set `FFXIV_GUIDE_DIR`, or `"bridge"` in `config.json` (`%APPDATA%\ffxiv-guide\` on Windows, `~/.config/ffxiv-guide/` on Linux). |
| Search finds no game names | Run `cache construire` once. |
| Anything else | `ffxiv-guide diagnostic`, then `ffxiv-guide version`. |

## 10. Coverage and limits

The catalogue uses the game client's data: gil vendors, gathering, fishing spots, recipes and some quest and
achievement rewards. When [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) is installed, its local
tables add duty chests and bosses (`butin`), monster drops and their zones, FATEs, retainer ventures and some items
required by quests. When a drop, a source or a scripted condition is missing from the local data, the answer shows a
limit or an unknown status instead of a guess. A quest can have special conditions on top of its quest prerequisites.
