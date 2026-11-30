// Farm mode: colours, in the Grand Company expert delivery window, the rows of the items obtained since the farm started.
//
// Addon "GrandCompanySupplyList" (AddonGrandCompanySupplyList): its ExpertDeliveryList is an AtkComponentList of row renderers;
// the agent (AgentGrandCompanySupply.ItemArray) lists the items asked. Each visible row is matched to its item by the item name
// shown in the row (never by position alone: a wrong colour is worse than none) and the row's node is tinted like the inventory.
// Read-only: nothing is clicked, selected or delivered. Rows that scroll out of view are recycled by the game: every draw sets
// every visible row again (colour or none).

using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GuideFFXIVTerminal;

internal sealed unsafe class GrandCompanyListHighlighter : IDisposable
{
    internal const string AddonName = "GrandCompanySupplyList";

    private readonly IAddonLifecycle lifecycle;
    private const long RefreshMilliseconds = 500;

    private readonly IGameGui gui;
    private readonly IGameInventory inventory;
    private readonly List<string> shown = [];
    private readonly List<Highlight> colours = [];
    private object? cachedPlan;
    private int cachedVersion = -1, cachedCount = -1, version;
    private long cachedAt = long.MinValue;
    private bool tinted;

    internal GrandCompanyListHighlighter(IAddonLifecycle lifecycle, IGameGui gui, IGameInventory inventory)
    {
        this.lifecycle = lifecycle;
        this.gui = gui;
        this.inventory = inventory;
        inventory.InventoryChanged += OnInventoryChanged;
        lifecycle.RegisterListener(AddonEvent.PreDraw, AddonName, OnDraw);
        lifecycle.RegisterListener(AddonEvent.PostDraw, AddonName, OnDraw);
    }

    private void OnInventoryChanged(IReadOnlyCollection<Dalamud.Game.Inventory.InventoryEventArgTypes.InventoryEventArgs> events) =>
        Interlocked.Increment(ref version);

    private void OnDraw(AddonEvent type, AddonArgs args)
    {
        var plan = HighlightPlan.Farm;
        if ((plan is null || plan.Count == 0) && !tinted)
            return;
        var addon = (AddonGrandCompanySupplyList*)args.Addon.Address;
        if (addon is null || !addon->IsVisible || addon->ExpertDeliveryList is null)
            return;
        Paint(addon, plan);
        tinted = plan is { Count: > 0 };
    }

    /// <summary>The row colours are worked out only when the plan or the inventory changed, or every 500 ms (the texts of every row
    /// are read for that); the tint itself is set again at every draw, as the game recycles the rows.</summary>
    private void Paint(AddonGrandCompanySupplyList* addon, IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? plan)
    {
        var list = addon->ExpertDeliveryList;
        var count = list->GetItemCount();
        var now = Environment.TickCount64;
        var currentVersion = Volatile.Read(ref version);
        if (!ReferenceEquals(cachedPlan, plan) || cachedVersion != currentVersion || cachedCount != count || now - cachedAt >= RefreshMilliseconds)
        {
            Compute(list, plan, count);
            (cachedPlan, cachedVersion, cachedCount, cachedAt) = (plan, currentVersion, count, now);
        }
        for (var row = 0; row < count && row < colours.Count; row++)
        {
            var renderer = list->GetItemRenderer(row);
            if (renderer is null || renderer->OwnerNode is null)
                continue;
            InventoryHighlighter.Tint(&renderer->OwnerNode->AtkResNode, colours[row]);
        }
    }

    private void Compute(AtkComponentList* list, IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? plan, int count)
    {
        colours.Clear();
        var agent = AgentGrandCompanySupply.Instance();
        for (var row = 0; row < count; row++)
        {
            var renderer = list->GetItemRenderer(row);
            var colour = Highlight.None;
            if (renderer is not null && renderer->OwnerNode is not null && plan is not null && agent is not null && list->IsItemVisible(row, false))
            {
                shown.Clear();
                Texts(&renderer->UldManager, shown, 3);
                if (Match(agent, shown) is { } item)
                    colour = plan.GetValueOrDefault((item, false), plan.GetValueOrDefault((item, true)));
            }
            colours.Add(colour);
        }
    }

    /// <summary>The item the row shows: the agent entry whose name appears in the row's texts (null when none or ambiguous).</summary>
    private static uint? Match(AgentGrandCompanySupply* agent, List<string> shown)
    {
        uint? found = null;
        for (var index = 0; index < agent->NumItems; index++)
        {
            var name = agent->ItemArray[index].ItemName.ToString();
            if (name.Length == 0 || !shown.Any(text => text.Contains(name, StringComparison.Ordinal)))
                continue;
            if (found is { } other && other != agent->ItemArray[index].ItemId)
                return null;
            found = agent->ItemArray[index].ItemId;
        }
        return found;
    }

    private static void Texts(AtkUldManager* manager, List<string> into, int depth)
    {
        for (var index = 0; index < manager->NodeListCount; index++)
        {
            var node = manager->NodeList[index];
            if (node is null)
                continue;
            if (node->Type == NodeType.Text)
                into.Add(((AtkTextNode*)node)->NodeText.ToString());
            else if ((ushort)node->Type >= 1000 && depth > 0)
            {
                var component = ((AtkComponentNode*)node)->Component;
                if (component is not null)
                    Texts(&component->UldManager, into, depth - 1);
            }
        }
    }

    public void Dispose()
    {
        inventory.InventoryChanged -= OnInventoryChanged;
        lifecycle.UnregisterListener(AddonEvent.PreDraw, AddonName, OnDraw);
        lifecycle.UnregisterListener(AddonEvent.PostDraw, AddonName, OnDraw);
        // Take the tint off the rows of a window that is still open (Dispose runs on the game thread).
        if (tinted && (AddonGrandCompanySupplyList*)gui.GetAddonByName(AddonName).Address is var addon && addon is not null && addon->ExpertDeliveryList is not null)
        {
            colours.Clear();
            for (var row = 0; row < addon->ExpertDeliveryList->GetItemCount(); row++)
            {
                var renderer = addon->ExpertDeliveryList->GetItemRenderer(row);
                if (renderer is not null && renderer->OwnerNode is not null)
                    InventoryHighlighter.Tint(&renderer->OwnerNode->AtkResNode, Highlight.None);
            }
        }
        tinted = false;
        HighlightPlan.Farm = null;
    }
}
