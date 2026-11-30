// In-game highlight of the `nettoyage` plan: slots of the inventory, armoury chest and saddlebag are tinted
// (red = to get rid of — NPC or Grand Company seals —, yellow = check). Read-only UI: nothing is sent to the servers.
//
// The windows do not say which bag page or armoury tab they show, so each window's displayed icons are matched
// against the candidate containers; when no container clearly matches, nothing is tinted (never a wrong colour).

using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed unsafe class InventoryHighlighter : IDisposable
{
    private static readonly GameInventoryType[] Bags =
        [GameInventoryType.Inventory1, GameInventoryType.Inventory2, GameInventoryType.Inventory3, GameInventoryType.Inventory4];
    private static readonly GameInventoryType[] Armoury =
    [
        GameInventoryType.ArmoryMainHand, GameInventoryType.ArmoryOffHand, GameInventoryType.ArmoryHead, GameInventoryType.ArmoryBody,
        GameInventoryType.ArmoryHands, GameInventoryType.ArmoryLegs, GameInventoryType.ArmoryFeets, GameInventoryType.ArmoryEar,
        GameInventoryType.ArmoryNeck, GameInventoryType.ArmoryWrist, GameInventoryType.ArmoryRings, GameInventoryType.ArmorySoulCrystal,
    ];
    private static readonly GameInventoryType[] Saddlebags =
        [GameInventoryType.SaddleBag1, GameInventoryType.SaddleBag2, GameInventoryType.PremiumSaddleBag1, GameInventoryType.PremiumSaddleBag2];

    private static readonly string[] GridNames =
        ["InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E", "InventoryGrid0", "InventoryGrid1", "InventoryGrid2", "InventoryGrid3", "InventoryGrid"];
    private static readonly string[] OtherNames = ["ArmouryBoard", "InventoryBuddy", "InventoryBuddy2"];

    private static IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Plan => HighlightPlan.Effective;

    private readonly IAddonLifecycle lifecycle;
    private readonly IGameInventory inventory;
    private readonly IGameGui gui;
    private readonly Lumina.Excel.ExcelSheet<Item> items;
    private readonly Dictionary<uint, uint> icons = [];
    private readonly HashSet<string> tinted = [];
    private readonly Dictionary<string, (long Draws, long Next)> seen = [];
    private readonly Dictionary<string, Cache> caches = [];
    private int version;

    internal InventoryHighlighter(IAddonLifecycle lifecycle, IGameInventory inventory, IGameGui gui, GameCatalog data)
    {
        this.lifecycle = lifecycle;
        this.inventory = inventory;
        this.gui = gui;
        items = data.Sheet<Item>();
        inventory.InventoryChanged += OnInventoryChanged;
        // Before and after the draw: the game may reset node colours on its own update.
        lifecycle.RegisterListener(AddonEvent.PreDraw, [.. GridNames, .. OtherNames], OnDraw);
        lifecycle.RegisterListener(AddonEvent.PostDraw, [.. GridNames, .. OtherNames], OnDraw);
    }

    private void OnDraw(AddonEvent type, AddonArgs args)
    {
        var plan = Plan;
        var name = args.AddonName;
        var (draws, next) = seen.GetValueOrDefault(name);
        seen[name] = (draws + 1, next);
        if (plan is null || plan.Count == 0)
        {
            HighlightPlan.Seen[name] = $"{draws + 1} dessin(s) · aucun plan à colorer (lance `nettoyage`)";
            if (tinted.Remove(name))
                Paint(name, (AtkUnitBase*)args.Addon.Address, null);
            return;
        }
        tinted.Add(name);
        Paint(name, (AtkUnitBase*)args.Addon.Address, plan);
    }

    /// <summary>What was worked out for one window: recomputed only when the plan or the inventory changed, or every 500 ms.</summary>
    private sealed class Cache
    {
        internal long At = long.MinValue;
        internal int Version = -1, Count = -1;
        internal object? Plan;
        internal readonly Highlight[] Colours = new Highlight[50];
    }

    private const long RefreshMilliseconds = 500;

    private void OnInventoryChanged(IReadOnlyCollection<Dalamud.Game.Inventory.InventoryEventArgTypes.InventoryEventArgs> events) =>
        Interlocked.Increment(ref version);

    private void Paint(string name, AtkUnitBase* addon, IReadOnlyDictionary<(uint, bool), Highlight>? plan)
    {
        if (addon is null || !addon->IsVisible)
            return;
        Span<nint> slots = stackalloc nint[50];
        var count = Slots(name, addon, slots);
        if (count == 0)
            return;
        if (!caches.TryGetValue(name, out var cache))
            caches[name] = cache = new Cache();
        var now = Environment.TickCount64;
        var currentVersion = Volatile.Read(ref version);
        if (!ReferenceEquals(cache.Plan, plan) || cache.Version != currentVersion || cache.Count != count || now - cache.At >= RefreshMilliseconds)
        {
            Compute(name, slots[..count], plan, cache);
            (cache.Plan, cache.Version, cache.Count, cache.At) = (plan, currentVersion, count, now);
        }
        // The game may reset node colours at any frame: the (cheap) tint is applied every draw, the work above only when stale.
        for (var index = 0; index < count; index++)
        {
            var slot = (AtkComponentDragDrop*)slots[index];
            if (slot is null || slot->OwnerNode is null)
                continue;
            var colour = cache.Colours[index];
            Tint(&slot->OwnerNode->AtkResNode, colour);
            if (slot->AtkComponentIcon is not null && slot->AtkComponentIcon->IconImage is not null)
                Tint(&slot->AtkComponentIcon->IconImage->AtkResNode, colour);
        }
    }

    private void Compute(string name, ReadOnlySpan<nint> slots, IReadOnlyDictionary<(uint, bool), Highlight>? plan, Cache cache)
    {
        Array.Clear(cache.Colours);
        if (plan is null)
            return;
        var container = Match(name, slots, out var score, out var sample);
        var coloured = 0;
        if (container is { } kind)
        {
            var content = inventory.GetInventoryItems(kind);
            for (var index = 0; index < slots.Length; index++)
            {
                var slot = (AtkComponentDragDrop*)slots[index];
                if (slot is null || slot->OwnerNode is null || index >= content.Length || content[index].BaseItemId == 0)
                    continue;
                var colour = plan.GetValueOrDefault((content[index].BaseItemId, content[index].IsHq));
                cache.Colours[index] = colour;
                if (colour != Highlight.None)
                    coloured++;
            }
        }
        var (draws, next) = seen.GetValueOrDefault(name);
        if (draws >= next)   // the text is rebuilt about once a second, not every frame
        {
            seen[name] = (draws, draws + 60);
            HighlightPlan.Seen[name] = $"{draws} dessin(s) · {slots.Length} case(s) · page reconnue : {(container?.ToString() ?? "aucune")} (accord {score:P0}) · {coloured} colorée(s) · icônes vues/attendues : {sample}";
        }
    }

    private static int Slots(string name, AtkUnitBase* addon, Span<nint> slots)
    {
        var count = 0;
        if (name.StartsWith("InventoryGrid", StringComparison.Ordinal))
            foreach (var slot in ((AddonInventoryGrid*)addon)->Slots)
                slots[count++] = (nint)slot.Value;
        else if (name == "ArmouryBoard")
            foreach (var slot in ((AddonArmouryBoard*)addon)->Slots)
                slots[count++] = (nint)slot.Value;
        else
        {
            // Saddlebag: its drag-and-drop components in node order (35 per page).
            for (var index = 0; index < addon->UldManager.NodeListCount && count < 50; index++)
            {
                var node = addon->UldManager.NodeList[index];
                if (node is null || (ushort)node->Type < 1000)
                    continue;
                var component = ((AtkComponentNode*)node)->Component;
                if (component is not null && component->GetComponentType() == ComponentType.DragDrop)
                    slots[count++] = (nint)component;
            }
            slots[..count].Reverse();   // node lists are stored last-to-first
        }
        return count;
    }

    /// <summary>The container whose slot icons match the window's icons (≥ 80 % of the filled slots), or null.</summary>
    private GameInventoryType? Match(string name, ReadOnlySpan<nint> slots, out double bestScoreOut, out string sample)
    {
        sample = "";
        ReadOnlySpan<GameInventoryType> candidates = name switch
        {
            "InventoryGrid0E" => Bags[..1], "InventoryGrid1E" => Bags[1..2], "InventoryGrid2E" => Bags[2..3], "InventoryGrid3E" => Bags[3..4],
            "ArmouryBoard" => Armoury,
            "InventoryBuddy" or "InventoryBuddy2" => Saddlebags,
            _ => Bags,
        };
        GameInventoryType? best = null;
        var bestScore = 0.0;
        var tie = false;
        foreach (var candidate in candidates)
        {
            var content = inventory.GetInventoryItems(candidate);
            int filled = 0, same = 0;
            for (var index = 0; index < slots.Length && index < content.Length; index++)
            {
                var slot = (AtkComponentDragDrop*)slots[index];
                var shown = slot is null || slot->AtkComponentIcon is null ? 0u : slot->AtkComponentIcon->IconId % 1_000_000;
                var expected = content[index].BaseItemId == 0 ? 0u : Icon(content[index].BaseItemId);
                if (shown == 0 && expected == 0)
                    continue;
                filled++;
                if (shown == expected)
                    same++;
            }
            if (filled == 0)
                continue;
            var score = (double)same / filled;
            if (sample.Length == 0 || score > bestScore)
            {
                var pairs = new List<string>();
                for (var index = 0; index < slots.Length && index < content.Length && pairs.Count < 4; index++)
                {
                    var slot = (AtkComponentDragDrop*)slots[index];
                    var shown = slot is null || slot->AtkComponentIcon is null ? 0u : slot->AtkComponentIcon->IconId;
                    if (shown != 0 || content[index].BaseItemId != 0)
                        pairs.Add($"{shown}/{(content[index].BaseItemId == 0 ? 0 : Icon(content[index].BaseItemId))}");
                }
                sample = $"{candidate}: " + string.Join(" ", pairs);
            }
            if (score > bestScore)
                (best, bestScore, tie) = (candidate, score, false);
            else if (Math.Abs(score - bestScore) < 1e-9)
                tie = true;
        }
        bestScoreOut = bestScore;
        return best is not null && bestScore >= 0.8 && !tie ? best : null;
    }

    private uint Icon(uint item)
    {
        if (!icons.TryGetValue(item, out var icon))
            icons[item] = icon = items.GetRowOrDefault(item)?.Icon ?? 0u;
        return icon;
    }

    internal static void Tint(AtkResNode* node, Highlight colour)
    {
        (short r, short g, short b) = colour switch
        {
            Highlight.Sell => ((short)90, (short)-40, (short)-40),
            Highlight.Check => ((short)70, (short)50, (short)-50),
            // Everything that should leave is red (seals or NPC: the list says which); seen in use: blue read as "keep".
            Highlight.Seals => ((short)90, (short)-40, (short)-40),
            _ => ((short)0, (short)0, (short)0),
        };
        node->AddRed = r;
        node->AddGreen = g;
        node->AddBlue = b;
    }

    public void Dispose()
    {
        inventory.InventoryChanged -= OnInventoryChanged;
        lifecycle.UnregisterListener(AddonEvent.PreDraw, [.. GridNames, .. OtherNames], OnDraw);
        lifecycle.UnregisterListener(AddonEvent.PostDraw, [.. GridNames, .. OtherNames], OnDraw);
        HighlightPlan.Current = null;
        // Remove the colours from the windows still open (on the game thread: Dispose runs there).
        foreach (var name in tinted)
        {
            var addon = (AtkUnitBase*)gui.GetAddonByName(name).Address;
            if (addon is not null)
                Paint(name, addon, null);
        }
        tinted.Clear();
    }
}
