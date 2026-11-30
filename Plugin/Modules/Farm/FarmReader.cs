// Game-thread parts of the farm mode: opening the duty finder, and the server info bar entry ("Sceaux +N").
// Lives in a *Reader.cs file: test builds cannot load game memory.

using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class FarmModule
{
    /// <summary>Game thread, start only. Sets the two boxes the duty finder keeps in ContentsFinder (when the duty allows an
    /// unrestricted party) and opens the finder on the duty (AgentContentsFinder.OpenRegularDuty). Never registers.</summary>
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        if (Parse(request.Query) != Action.Start || !Choices.TryGetValue(request, out var choice) || choice.Duty is not { } duty)
            return null;
        bool? unrestricted = null, levelSync = null;
        try
        {
            // Full level 100: unrestricted party on, level sync off. Both are the game's own settings (ContentsFinder).
            if (duty.Unrestricted && ContentsFinder.Addresses.Instance.Value != 0 && ContentsFinder.Instance() is var finder && finder is not null)
            {
                finder->IsUnrestrictedParty = true;
                finder->IsLevelSync = false;
                unrestricted = true;
                levelSync = false;
            }
            if (AgentContentsFinder.Addresses.OpenRegularDuty.Value == 0)
                return new FarmSnapshot(false, unrestricted, levelSync, "fonction du jeu introuvable pour cette version");
            var agent = AgentContentsFinder.Instance();
            if (agent is null)
                return new FarmSnapshot(false, unrestricted, levelSync, "fenêtre de mission indisponible");
            agent->OpenRegularDuty(duty.Id, false);
            return new FarmSnapshot(true, unrestricted, levelSync, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new FarmSnapshot(false, unrestricted, levelSync, error.GetType().Name);
        }
    }
}

/// <summary>The bar entry and the in-game colours of the running farm. Everything runs on the framework thread: created when a
/// farm starts (or is found on disk after a reload), removed when it stops and on plugin unload. Light: the inventory is read
/// when it changes (at most twice a second) and otherwise every 2.5 s.</summary>
internal sealed class FarmTicker : IDisposable
{
    private const string EntryTitle = "Guide FFXIV : farm";
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(2500), Fast = TimeSpan.FromMilliseconds(500);

    private readonly IFramework framework;
    private readonly IDtrBar dtr;
    private readonly IGameInventory inventory;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IPluginLog log;
    private readonly GameCatalog catalog;
    private readonly string directory;
    private readonly Lazy<Dictionary<uint, int>> sealsByLevel;
    private IDtrBarEntry? entry;
    private long last;
    private volatile bool dirty;
    private string key = "";
    private bool warned;

    internal FarmTicker(IFramework framework, IDtrBar dtr, IGameInventory inventory, IClientState client, IPlayerState player,
        IPluginLog log, GameCatalog catalog, string directory)
    {
        (this.framework, this.dtr, this.inventory, this.client, this.player, this.log, this.catalog, this.directory) =
            (framework, dtr, inventory, client, player, log, catalog, directory);
        sealsByLevel = new(() => NettoyageModule.SealsByLevel(catalog.Game.GetExcelSheet<GCSupplyDutyReward>()!));
        framework.Update += OnUpdate;
        inventory.InventoryChanged += OnInventoryChanged;
    }

    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events) => dirty = true;

    private void OnUpdate(IFramework _)
    {
        var now = Environment.TickCount64;
        var wait = dirty ? Fast : Slow;
        if (now - last < wait.TotalMilliseconds)
            return;
        last = now;
        dirty = false;
        try
        {
            Refresh();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!warned)
                log.Warning(error, "Le mode farm n’a pas pu mettre à jour la barre d’info.");
            warned = true;
        }
    }

    private void Refresh()
    {
        key = client.IsLoggedIn ? ActivityReader.Key(player.ContentId) : "";
        var session = key.Length == 0 ? null : FarmStore.Get(key, directory);
        if (session is null)
        {
            Remove();
            HighlightPlan.Farm = null;
            return;
        }
        Loc.Lang = session.Lang;
        var paused = FarmStore.IsPaused(key);
        entry ??= Create();
        var items = catalog.Game.GetExcelSheet<Item>(Loc.GameLanguage)!;
        var worn = new HashSet<uint>();
        foreach (var slot in inventory.GetInventoryItems(GameInventoryType.EquippedItems))
            if (slot.BaseItemId != 0)
                worn.Add(slot.BaseItemId);
        var gained = FarmCalc.Gained(session.Baseline, FarmCalc.Held(LiveCharacter.ReadSellableStacks(inventory)), worn);
        var report = FarmCalc.Report(gained, id => items.GetRowOrDefault(id), sealsByLevel.Value);
        HighlightPlan.Farm = paused ? null : report.Plan();
        entry.Shown = true;
        if (paused)
        {
            Show(Loc.T("Farm ⏸"), Loc.F("{0} : affichage en pause. Clique pour le relancer.", session.DutyName));
            return;
        }
        Show(Loc.F("Sceaux +{0}", FarmCalc.Number(report.Seals)), Tooltip(session, report));
    }

    private string Tooltip(FarmSession session, FarmReport report)
    {
        var lines = new List<string>
        {
            Loc.F("Farm : {0}", session.DutyName),
            Loc.F("{0} objet(s) obtenu(s) depuis le départ : {1} à livrer (≈ {2} sceaux), {3} à vendre.", report.Items, report.SealItems, FarmCalc.Number(report.Seals), report.SellItems),
        };
        lines.AddRange(report.Lines.Where(line => line.Target == "sceaux").Take(3).Select(line => Loc.F("  {0} ×{1} · {2}", line.Name, line.Quantity, FarmCalc.Number(line.Seals))));
        if (session.SealItem != 0 && session.Cap is { } cap)
        {
            var held = 0;
            foreach (var slot in inventory.GetInventoryItems(GameInventoryType.Currency))
                if (slot.BaseItemId == session.SealItem)
                    held = slot.Quantity;
            lines.Add(Loc.F("Plafond de sceaux restant : {0}", FarmCalc.Number(Math.Max(0, cap - held))));
        }
        lines.Add(Loc.T("Clic : pause ou reprise de l’affichage."));
        return string.Join('\n', lines);
    }

    private void Show(string text, string tooltip)
    {
        entry!.Text = new SeString(new TextPayload(text));
        entry.Tooltip = new SeString(new TextPayload(tooltip));
    }

    private IDtrBarEntry Create()
    {
        var created = dtr.Get(EntryTitle);
        // A click only toggles the display (and the colours): nothing is sent to the game.
        created.OnClick = _ =>
        {
            if (key.Length > 0)
                FarmStore.TogglePause(key);
            last = 0;
        };
        return created;
    }

    private void Remove()
    {
        if (entry is null)
            return;
        entry.Remove();
        entry = null;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        inventory.InventoryChanged -= OnInventoryChanged;
        Remove();
        HighlightPlan.Farm = null;
    }
}
