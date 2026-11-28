# Writing a module (new commands)

Read `ARCHITECTURE.md` first. A module answers one or more terminal commands. It lives in
`Plugin/Modules/<Area>/` and is found automatically (no dispatcher edit).

## Files of a module

| File | Thread | Built in tests? | Role |
| --- | --- | --- | --- |
| `XxxModule.cs` | background | yes | `IGuideModule`: `Modes`, `Needs`, `Run`. Pure logic from sheets + snapshot. |
| `XxxSnapshot.cs` (optional) | — | yes | Plain record copied from game memory. Every part nullable = "not read". |
| `XxxReader.cs` (optional) | game | **no** | Fills the snapshot from `IUnlockState`, `IPlayerState`, FFXIVClientStructs. Called from `ReadGame`. |
| `tests/offline/Modules/XxxModuleTests.cs` | — | — | `internal static class XxxModuleTests { internal static void Run(GameCatalog catalog) }` |

`ReadGame` must stay in a `*Reader.cs` file (the test project excludes those, since game memory
does not exist there). Pattern:

```csharp
// XxxModule.cs (tested)
internal sealed partial class XxxModule : IGuideModule
{
    public IReadOnlyCollection<string> Modes => ["xxx"];
    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.None;
    public GuideReply Run(ModuleContext context, GuideRequest request) { ... context.SnapshotAs<XxxSnapshot>() ... }
}
// XxxReader.cs (plugin only)
internal sealed partial class XxxModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => XxxReader.Read(context);
}
```

Tests give the snapshot through `new TestCharacter { ModuleData = new XxxSnapshot(...) }` and run
requests with `Expect.Run(catalog, character, "xxx", "query", options)` (see `TestSupport.cs`).

## Request

`GuideRequest.Query` = free words. `request.Option("budget")`, `request.Flag("solo")`,
`request.Number("budget")` read `--options`. The shared terminal registry lives in `terminal/guide_ffxiv/commands.py` (`COMMANDS`).
Add new options there so the CLI, the cockpit form and command help agree.

## Answer rules (mandatory)

* French player text, exact French game names: always read names from the French sheets
  (`context.Data.Sheet<T>()`), never from a `RowRef.Value` of a sheet without text (they resolve in English).
* First line = one-sentence summary (counts, %). Then groups. Keep lines readable in a terminal.
* Every value says where it comes from, with these words only:
  `détecté` (read in game memory now), `calculé` (derived from game data),
  `estimé` (hypothesis: say which), `manuel` (noted by the player),
  `en cache (relevé il y a X)` (read earlier, saved locally), `non lu` (say how to make it readable,
  e.g. « ouvre le prisme mirage une fois »).
* Never invent a value. Unknown stays unknown and says so.
* Never mix up: exists in the game / unlocked / accessible now / completed.
* No rule specific to one character. Everything data-driven from the sheets.
* Locations: zone, coordinates, nearest aetheryte and aethernet shard when available
  (`Locator` in `Plugin/Activities/Locator.cs`, `GameCatalog.Position/Pin/Zone`).
* Map: build `MapPin`s and call `context.Map?.Show(pins, title)` when the player asks for the map.
* `--json`: set `Data` on the reply (`new GuideReply(true, lines) { Data = ... }`) with plain
  records (ids, names, counts, states). Keep it stable.
* Long lists: cap at ~25 lines and say how to see more (« … et 120 autres : `collection montures --manquants` »).
* Performance: build heavy indexes once (static `Lazy` keyed on the catalog or fields in `GameCatalog`
  style); a command should answer in well under a second after the first call.
* Local files (caches, history): under `context.StorageDirectory/<module>/<CharacterKey>/`, JSON,
  written atomically (temp file + move). When `StorageDirectory` is null (tests), keep in memory.
* Read-only assistant: never call a game function that changes anything (no buying, no moving items).
  Only call native functions after checking their address is resolved.

## Build and test

```bash
dalamud_dir="$HOME/.xlcore/dalamud/Hooks/15.0.4.1"
sqpack="/chemin/vers/FINAL FANTASY XIV Online/game/sqpack"
(cd Plugin && dotnet build -c Release -p:DalamudPath="$dalamud_dir")
dotnet run --project tests/offline -c Release -p:DalamudPath="$dalamud_dir" -- "$sqpack"
python3 -m unittest discover -s tests
```
