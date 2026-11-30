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
using AgentMap = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap;
using GameMapType = FFXIVClientStructs.FFXIV.Client.UI.Agent.MapType;

namespace GuideFFXIVTerminal;

internal sealed partial class FarmModule
{
    /// <summary>Game thread, start only: the opening of the plan, never a click on "Register". Mission: sets the two boxes the
    /// duty finder keeps in ContentsFinder (when the duty allows an unrestricted party) and opens the finder on the duty
    /// (AgentContentsFinder.OpenRegularDuty). Recette: AgentRecipeNote.OpenRecipeByRecipeId. Recolte: AgentGatheringNote.
    /// OpenGatherableByItemId. Carte: AgentMap.SetFlagMapMarker + OpenMap. Each call is made only when its address was found.</summary>
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        if (Parse(request.Query) != Action.Start || !Choices.TryGetValue(request, out var choice) || choice.Plan is not { } plan)
            return null;
        // Garde-fous (bug du 30/11 : la relecture de l'app relançait `farm doma` toutes les 10 s → fenêtre de mission rouverte en
        // boucle, en instance aussi) : rien ne s'ouvre si ce farm tourne déjà, ni en instance, ni pendant un changement de zone.
        if (FarmStore.Get(context.CharacterKey, context.StorageDirectory) is { } running && running.PlanId == plan.Id)
            return null;
        var conditions = FFXIVClientStructs.FFXIV.Client.Game.Conditions.Instance();
        if (conditions != null && (conditions->BoundByDuty || conditions->BoundByDuty56 || conditions->BetweenAreas || conditions->BetweenAreas51))
            return null;
        bool? unrestricted = null, levelSync = null;
        try
        {
            var open = plan.Ouverture;
            switch (open.Type)
            {
                case FarmOuvertureType.Mission when choice.Duty is { } duty:
                    // Full level 100: unrestricted party on, level sync off. Both are the game's own settings (ContentsFinder).
                    if (duty.Unrestricted && ContentsFinder.Addresses.Instance.Value != 0 && ContentsFinder.Instance() is var finder && finder is not null)
                    {
                        finder->IsUnrestrictedParty = true;
                        finder->IsLevelSync = false;
                        unrestricted = true;
                        levelSync = false;
                    }
                    var finderAgent = AgentContentsFinder.Addresses.OpenRegularDuty.Value == 0 ? null : AgentContentsFinder.Instance();
                    if (finderAgent is null)
                        return new FarmSnapshot(false, unrestricted, levelSync, "fonction du jeu introuvable pour cette version");
                    finderAgent->OpenRegularDuty(duty.Id, false);
                    break;
                case FarmOuvertureType.Recette:
                    if (choice.RecipeId == 0)
                        return new FarmSnapshot(false, null, null, "aucune recette ne fabrique cet objet");
                    var recipeAgent = AgentRecipeNote.Addresses.OpenRecipeByRecipeIdInternal.Value == 0 ? null : AgentRecipeNote.Instance();
                    if (recipeAgent is null)
                        return new FarmSnapshot(false, null, null, "fonction du jeu introuvable pour cette version");
                    recipeAgent->OpenRecipeByRecipeId(choice.RecipeId);
                    break;
                case FarmOuvertureType.Recolte:
                    var gatheringAgent = AgentGatheringNote.Addresses.OpenGatherableByItemId.Value == 0 ? null : AgentGatheringNote.Instance();
                    if (gatheringAgent is null)
                        return new FarmSnapshot(false, null, null, "fonction du jeu introuvable pour cette version");
                    gatheringAgent->OpenGatherableByItemId((ushort)open.Id);
                    break;
                case FarmOuvertureType.Carte:
                    var map = AgentMap.Addresses.SetFlagMapMarker.Value == 0 || AgentMap.Addresses.OpenMap.Value == 0 ? null : AgentMap.Instance();
                    if (map is null)
                        return new FarmSnapshot(false, null, null, "fonction de carte introuvable pour cette version");
                    var world = context.Data.MapToWorld(open.Territoire, new System.Numerics.Vector2(open.X, open.Y));
                    var mapId = context.Data.Sheet<TerritoryType>().GetRowOrDefault(open.Territoire)?.Map.RowId ?? 0;
                    if (world is not { } point || mapId == 0)
                        return new FarmSnapshot(false, null, null, "lieu inconnu dans les données du jeu");
                    map->FlagMarkerCount = 0;
                    map->SetFlagMapMarker(open.Territoire, mapId, new System.Numerics.Vector3(point.X, 0, point.Y), MapIcons.Flag);
                    map->AgentInterface.Hide();   // an open map does not refresh
                    map->OpenMap(mapId, open.Territoire, plan.Nom, GameMapType.FlagMarker);
                    break;
                default:
                    return null;
            }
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
        var gained = FarmCalc.Candidates(session, FarmCalc.Held(LiveCharacter.ReadSellableStacks(inventory)), worn, id => items.GetRowOrDefault(id),
            sealsByLevel.Value, FarmCalc.DutyLevel(catalog, session));
        var report = FarmCalc.Report(gained, id => items.GetRowOrDefault(id), sealsByLevel.Value, FarmStore.Price);
        var seals = session.SealItem == 0 ? 0 : HeldOf(GameInventoryType.Currency, session.SealItem);
        if (session.SealStart < 0 && session.SealItem != 0)   // session d'avant ce calcul : on part du solde actuel
            FarmStore.Put(key, session = session with { SealStart = seals }, directory);
        var earned = session.SealStart < 0 ? 0 : seals - session.SealStart;
        var gils = HeldOf(GameInventoryType.Currency, 1);
        HighlightPlan.Farm = paused ? null : report.Plan();
        entry.Shown = true;
        if (paused)
        {
            Show(Loc.T("Farm ⏸"), Loc.F("{0} : affichage en pause. Clique pour le relancer.", session.DutyName));
            return;
        }
        Show(session.Counter == FarmCompteur.Gils ? Loc.F("Gils {0}", FarmCalc.Signed(FarmModule.GilsSince(session, gils, report)))
            : Loc.F("Sceaux {0} · {1} à livrer", FarmCalc.Signed(earned), FarmCalc.Number(report.Seals)), Tooltip(session, report, gils));
    }

    private string Tooltip(FarmSession session, FarmReport report, long gils)
    {
        var lines = new List<string> { Loc.F("Farm : {0}", session.DutyName) };
        if (session.Counter == FarmCompteur.Gils)
        {
            lines.Add(Loc.F("Gils gagnés : {0} · objets obtenus : {1} (≈ {2})", FarmCalc.Signed(gils - session.GilStart), report.Items, Gil.Format(report.Worth)));
            lines.AddRange(report.Lines.OrderByDescending(line => line.Value).Take(3).Select(line => Loc.F("  {0} ×{1} · {2}", line.Name, line.Quantity, Gil.Format(line.Value))));
        }
        else
        {
            if (session.SealItem != 0 && session.SealStart >= 0)
                lines.Add(Loc.F("Sceaux gagnés depuis le départ (livraisons comprises) : {0}", FarmCalc.Signed(HeldOf(GameInventoryType.Currency, session.SealItem) - session.SealStart)));
            lines.Add(Loc.F("Encore à livrer : {0} pièce(s) ≈ {1} sceaux (tout le set livrable du donjon, sacs et arsenal) · {2} à vendre au PNJ.", report.SealItems, FarmCalc.Number(report.Seals), report.SellItems));
            lines.AddRange(report.Lines.Where(line => line.Target == "sceaux").Take(3).Select(line => Loc.F("  {0} ×{1} · {2}", line.Name, line.Quantity, FarmCalc.Number(line.Seals))));
            if (session.SealItem != 0 && session.Cap is { } cap)
                lines.Add(Loc.F("Plafond de sceaux restant : {0}", FarmCalc.Number(Math.Max(0, cap - (int)HeldOf(GameInventoryType.Currency, session.SealItem)))));
        }
        lines.Add(Loc.T("Clic : pause ou reprise de l’affichage."));
        return string.Join('\n', lines);
    }

    /// <summary>Quantity of an item in a container (gils and seals live in the currency container).</summary>
    private long HeldOf(GameInventoryType container, uint item)
    {
        long held = 0;
        foreach (var slot in inventory.GetInventoryItems(container))
            if (slot.BaseItemId == item)
                held += slot.Quantity;
        return held;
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
