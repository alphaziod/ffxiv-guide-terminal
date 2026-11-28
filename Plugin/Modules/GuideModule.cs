// Plug-in point for the newer commands (collections, reputations, market, history…).
//
// A module owns one or more terminal commands. It works in two steps:
//   1. ReadGame (game thread, optional): copies what it needs from game memory into a plain
//      snapshot object. Lives in a *Reader.cs file, because test builds cannot load game memory.
//   2. Run (background thread): builds the French answer from the sheets, the snapshot and the
//      shared services. Must never touch game memory: everything comes from ModuleContext.
//
// Modules are found by reflection (every non-abstract IGuideModule with a parameterless
// constructor), so adding a module never requires editing the dispatcher.

using System.Reflection;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;

namespace GuideFFXIVTerminal;

/// <summary>Character data the existing reader must load before a module runs.</summary>
[Flags]
internal enum ModuleNeeds
{
    None = 0,
    /// <summary>Quest completion flags and tribal reputations (ICharacter.Completed, Reputation).</summary>
    Quests = 1,
    /// <summary>Unlocked aetherytes (ICharacter.UnlockedAetherytes).</summary>
    Teleports = 2,
    /// <summary>Aether currents and flying zones.</summary>
    Flight = 4,
    /// <summary>Mark bills held.</summary>
    Hunts = 8,
    /// <summary>The activity tracker snapshot (ICharacter.Activities): currencies, retainers, roulettes…</summary>
    Activities = 16,
}

/// <summary>What a module may use while reading game memory (game thread only).</summary>
/// <param name="CharacterKey">Anonymous key of the character (hash of the content id), for local files.</param>
/// <param name="StorageDirectory">Plugin folder for local caches (one sub-folder per module is a good habit).</param>
internal sealed record GameReadContext(GameCatalog Data, IUnlockState Unlocks, IPlayerState Player, IClientState Client,
    IGameInventory Inventory, string CharacterKey, string StorageDirectory);

/// <summary>Everything a module may use to answer (background thread).</summary>
/// <param name="Snapshot">Object returned by ReadGame, or null (not read, or test without game).</param>
/// <param name="StorageDirectory">Plugin folder for local data, or null in tests (keep data in memory then).</param>
internal sealed record ModuleContext(GameCatalog Data, ICharacter Character, object? Snapshot, IMarket? Market,
    IMapDisplay? Map, IActivityLog ActivityLog, DateTimeOffset Now, TimeZoneInfo Zone, string? StorageDirectory)
{
    /// <summary>Snapshot cast to the module's own type, or null.</summary>
    internal T? SnapshotAs<T>() where T : class => Snapshot as T;

    /// <summary>Formats a UTC instant at the player's local time ("sam. 28 nov. 16:00").</summary>
    internal string Local(DateTimeOffset instant) => ResetClock.Format(instant, Now, Zone);
}

/// <summary>A reader whose game-thread work is split into small parts, each run on its own frame, so a long
/// read never stalls one frame (measured: reading every collection at once held the game thread 38 ms).</summary>
internal interface ISteppedReader
{
    /// <summary>Background thread: the parts to read, as plain data, one per frame.</summary>
    IReadOnlyList<object> Steps(GameCatalog data, GuideRequest request);

    /// <summary>Game thread: reads one part (implemented next to the module's other game reads).</summary>
    object? ReadStep(GameReadContext context, object step) => null;

    /// <summary>Background thread: the module snapshot built from every part's result (in order).</summary>
    object? Combine(IReadOnlyList<object?> parts);
}

internal interface IGuideModule
{
    /// <summary>Terminal commands handled by this module (lower case, no accents).</summary>
    IReadOnlyCollection<string> Modes { get; }

    /// <summary>Character data the plugin must load for this request.</summary>
    ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.None;

    /// <summary>Background thread, before <see cref="ReadGame"/>: build the indexes ReadGame uses, so the game thread
    /// only reads game memory (measured: a first `collection` held the game thread 123 ms while building its catalog).</summary>
    void Prepare(GameCatalog data, GuideRequest request) { }

    /// <summary>Game thread. Copy what the module needs into a plain object. Default: nothing.</summary>
    object? ReadGame(GameReadContext context, GuideRequest request) => null;

    /// <summary>Background thread. The answer, in French.</summary>
    GuideReply Run(ModuleContext context, GuideRequest request);
}

internal static class GuideModules
{
    /// <summary>
    /// Held while a guide request runs. The shared lazy indexes are not built for concurrent use, so the
    /// background cache builder takes it step by step and terminal requests wait at most one step.
    /// </summary>
    internal static readonly object RunLock = new();

    private static readonly Lazy<Dictionary<string, IGuideModule>> ByMode = new(() =>
    {
        var modules = new Dictionary<string, IGuideModule>(StringComparer.Ordinal);
        foreach (var type in typeof(GuideModules).Assembly.GetTypes()
                     .Where(type => !type.IsAbstract && !type.IsInterface && typeof(IGuideModule).IsAssignableFrom(type))
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes) is not { } constructor)
                continue;
            var module = (IGuideModule)constructor.Invoke(null);
            foreach (var mode in module.Modes)
                if (!modules.TryAdd(mode, module))
                    throw new InvalidOperationException($"Commande « {mode} » déclarée deux fois ({modules[mode].GetType().Name}, {type.Name}).");
        }
        return modules;
    });

    internal static IGuideModule? For(string? mode) => mode is null ? null : ByMode.Value.GetValueOrDefault(mode);

    internal static IReadOnlyCollection<string> AllModes => ByMode.Value.Keys;

    /// <summary>Option value from the request ("--min 5000" arrives as options["min"] = "5000").</summary>
    internal static string? Option(this GuideRequest request, string name) =>
        request.Options is { } options && options.TryGetValue(name, out var value) ? value : null;

    /// <summary>True for a flag option ("--solo" arrives as options["solo"] = "true").</summary>
    internal static bool Flag(this GuideRequest request, string name) =>
        request.Option(name) is { } value && value is "true" or "1" or "oui";

    internal static long? Number(this GuideRequest request, string name) =>
        long.TryParse(request.Option(name)?.Replace(" ", "").Replace(" ", ""), out var value) ? value : null;
}
