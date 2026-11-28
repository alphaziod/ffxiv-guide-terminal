// `nettoyage`: inventory clean-up, SIMULATION ONLY. Nothing is ever sold, moved or discarded by the plugin.
//
// Dalamud's plugin restrictions forbid interacting with the game servers "automatic[ally] ... without direct
// interaction from the user": selling for the player is out of scope. This module proposes, explains and totals;
// the player sells by hand at an NPC.
//
// Order: absolute protections first (worn, gear sets, unlearned collection items, dyes, unique/rare, no NPC price,
// unknown value, keep list), then the rules the player can switch off one by one.

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <param name="GearsetItems">Item ids saved in gear sets, or null when not read.</param>
/// <param name="Mirage">Glamour dresser and armoire, read live (null parts when the game has not loaded them).</param>
internal sealed record NettoyageSnapshot(IReadOnlySet<uint>? GearsetItems, MirageSnapshot? Mirage = null);

/// <summary>Player settings (plugin folder, nettoyage.json): rules on/off, keep and sell lists, thresholds.</summary>
internal sealed class NettoyageSettings
{
    public Dictionary<string, bool> Regles { get; set; } = new()
    {
        ["faible-valeur"] = true, ["doublons"] = true, ["obsoletes"] = true, ["garder-valeur"] = true,
        ["coiffeuse"] = true, ["sceaux"] = true, ["meilleur-ilvl"] = true,
    };
    /// <summary>Tint the plan in the game's inventory, armoury and saddlebag windows (read-only UI).</summary>
    public bool Surbrillance { get; set; } = true;
    /// <summary>"normal" or "montures": old duty loot (mount farming) goes to the NPC list instead of "check".</summary>
    public string Profil { get; set; } = "normal";
    public HashSet<uint> Garder { get; set; } = [];
    public HashSet<uint> Vendre { get; set; } = [];
    /// <summary>Market gain over the NPC price above which an item is kept for the market board (gils).</summary>
    public int SeuilGarder { get; set; } = 1000;
    /// <summary>Gear below the highest job level minus this is "obsolete" (always checked by hand: glamour).</summary>
    public int EcartObsolete { get; set; } = 20;
    public bool GarderUnExemplaire { get; set; } = true;
    /// <summary>Kept for a future version; always false: the plugin never sells (Dalamud restrictions).</summary>
    public bool ModeAutomatique { get; set; }
}

internal sealed partial class NettoyageModule : IGuideModule
{
    internal static readonly string[] RuleNames = ["meilleur-ilvl", "faible-valeur", "doublons", "obsoletes", "garder-valeur", "coiffeuse", "sceaux"];

    private const uint MountAction = 1322, MinionAction = 853, CardAction = 3357, OrnamentAction = 20086,
        BuddyEquipAction = 1013, UnlockLinkAction = 2633, GlassesAction = 37312, OrchestrionRollCategory = 94;

    private static readonly Dictionary<string, NettoyageSettings> Memory = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public IReadOnlyCollection<string> Modes => ["nettoyage"];

    internal sealed record Proposal(uint Id, string Name, bool Hq, int Quantity, int Slots, string[] Places, string Group,
        string Reason, double VendorTotal, double? MarketNet)
    {
        public int Rarity { get; init; }
        public int Copies { get; init; }
        public int? Seals { get; init; }
        public string? Recycle { get; init; }
    }

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var settings = Load(context);
        var words = request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 0)
            return Configure(context, settings, words);

        var data = context.Data;
        var character = context.Character;
        var items = data.Sheet<Item>();
        var snapshot = context.SnapshotAs<NettoyageSnapshot>();
        var worn = character.EquippedItems.ToHashSet();
        var dyeCategory = data.Sheet<ItemUICategory>().FirstOrDefault(row => row.Name.ExtractText() == "Teinture").RowId;
        var topLevel = character.JobLevels.Values.DefaultIfEmpty(0).Max();
        var (dresser, armoire, dresserNote) = GlamourStorage(context, snapshot?.Mirage);
        var sealsByLevel = data.Sheet<GCSupplyDutyReward>().ToDictionary(row => row.RowId, row => (int)row.SealsExpertDelivery);
        var mountFarm = settings.Profil == "montures";
        var jobs = data.Sheet<ClassJob>();

        // One group per item and quality; each stack is one inventory slot.
        var groups = character.Stacks.Where(stack => stack.ItemId > 0 && stack.Quantity > 0)
            .GroupBy(stack => (stack.ItemId, stack.Hq)).ToArray();
        if (groups.Length == 0)
            return GuideReply.Error("Inventaire non lu : attends que le personnage soit chargé.");

        // Gear: keep the highest item level per class and slot (two rings), everything else leaves (the player checks).
        var best = Rule(settings, "meilleur-ilvl")
            ? BestGear.Compute(data, groups.Select(group => (group.Key.ItemId, group.Key.Hq))
                .Concat(worn.Select(id => (id, false))).Concat((snapshot?.GearsetItems ?? new HashSet<uint>()).Select(id => (id, false))), character.JobLevels)
            : null;

        var tradable = groups.Select(group => group.Key.ItemId).Where(id => items.GetRowOrDefault(id) is { } row && TradeGuide.IsTradable(row)).Distinct().ToArray();
        IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice>? prices = null;
        double tax = 0.05;
        string marketNote;
        try
        {
            if (context.Market is { } market && tradable.Length > 0)
            {
                prices = market.Prices(tradable, character.HomeWorldId);
                tax = market.TaxRate(character.HomeWorldId).Rate;
            }
            marketNote = prices is null ? "prix du marché non lus" : $"prix Universalis du monde d’origine, taxe {Gil.Rate(tax * 100)} % déduite";
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            marketNote = "Universalis injoignable : aucun prix du marché, donc rien n’est proposé à la vente pour les objets échangeables";
        }

        var proposals = new List<Proposal>();
        foreach (var group in groups)
        {
            if (items.GetRowOrDefault(group.Key.ItemId) is not { } row || row.Name.IsEmpty)
                continue;
            var quantity = group.Sum(stack => stack.Quantity);
            var slots = group.Count();
            var places = group.Select(stack => stack.Place).Distinct().ToArray();
            var vendor = row.PriceLow * quantity * (group.Key.Hq ? 1.1 : 1);
            MarketPrice? price = null;
            prices?.TryGetValue((row.RowId, group.Key.Hq), out price);
            var net = price?.SellPrice is { } unit ? unit * quantity * (1 - tax) : (double?)null;
            var isGear = row.EquipSlotCategory.RowId > 0;
            var name = row.Name.ExtractText();

            var seals = isGear && row.Rarity is 2 or 3 && sealsByLevel.TryGetValue(row.LevelItem.RowId, out var perItem) && perItem > 0 ? perItem : (int?)null;
            var recycling = row.Desynth > 0 && row.ClassJobRepair.RowId > 0 && jobs.GetRowOrDefault(row.ClassJobRepair.RowId) is { } repair
                ? $"désynthèse ({repair.Name.ExtractText()})" : row.AetherialReduce > 0 ? "réduction éthérée" : null;

            Proposal Make(string target, string reason, int sellSlots = -1, int sellQuantity = -1)
            {
                var q = sellQuantity < 0 ? quantity : sellQuantity;
                return new(row.RowId, name, group.Key.Hq, q, sellSlots < 0 ? slots : sellSlots, places, target, reason,
                    row.PriceLow * q * (group.Key.Hq ? 1.1 : 1), net is { } n && quantity > 0 ? n / quantity * q : null)
                {
                    Rarity = row.Rarity, Copies = quantity, Seals = seals is { } s ? s * q : null, Recycle = recycling,
                };
            }

            // Gear that would leave the inventory: Grand Company expert delivery first when it pays in seals.
            Proposal Leave(string target, string reason, int sellSlots = -1, int sellQuantity = -1) =>
                Rule(settings, "sceaux") && seals is { } paid
                    ? Make("sceaux", $"livraison experte ≈ {paid} sceaux par pièce (PNJ : {Gil.Format(row.PriceLow * (group.Key.Hq ? 1.1 : 1))}) — {reason}", sellSlots, sellQuantity)
                    : Make(target, reason, sellSlots, sellQuantity);

            // ── absolute protections ──
            string? protection =
                worn.Contains(row.RowId) ? "porté en ce moment" :
                snapshot?.GearsetItems?.Contains(row.RowId) == true ? "enregistré dans un set d’équipement" :
                isGear && snapshot?.GearsetItems is null ? "sets d’équipement non lus : protégé par prudence" :
                settings.Garder.Contains(row.RowId) ? "dans ta liste « garder »" :
                IsCollectionUnlock(data, row) ? CollectionState(character, row) :
                row.ItemUICategory.RowId == dyeCategory && dyeCategory != 0 ? "teinture (jamais proposée)" :
                null;
            if (protection is null && best is null && isGear && Rule(settings, "coiffeuse") && row.PriceLow > 0
                && (dresser?.Contains(row.RowId) == true || armoire?.Contains(row.RowId) == true)
                && !(net is { } worth && worth - vendor >= settings.SeuilGarder))
            {
                proposals.Add(Leave("vendre", dresser?.Contains(row.RowId) == true
                    ? "déjà dans la coiffeuse mirage : cette copie peut partir (le glamour est gardé)"
                    : "déjà rangé dans l’armoire : cette copie peut partir"));
                continue;
            }
            var gearByLevel = isGear && best is not null;
            protection ??=
                row.IsUnique && !gearByLevel ? "objet unique (à vérifier toi-même)" :
                row.Rarity >= 4 && !gearByLevel ? "rareté élevée (à vérifier toi-même)" :
                row.IsIndisposable ? "objet protégé par le jeu" :
                row.PriceLow == 0 ? "aucun PNJ ne le rachète" :
                TradeGuide.IsTradable(row) && net is null && !gearByLevel ? "valeur au marché inconnue" :
                null;
            if (protection is not null && !protection.StartsWith("objet de collection appris", StringComparison.Ordinal))
            {
                proposals.Add(Make("proteges", protection));
                continue;
            }

            if (settings.Vendre.Contains(row.RowId))
            {
                proposals.Add(Make("vendre", $"dans ta liste « vendre » · PNJ {Gil.Format(vendor)}"));
                continue;
            }
            if (gearByLevel)
            {
                var key = (row.RowId, group.Key.Hq);
                // Mount farming profile: old duty loot leaves unless a class actually played needs it.
                if (mountFarm && data.Supplemental.HasDutySource(row.RowId) && !best!.KeptForPlayed.Contains(key))
                {
                    proposals.Add(Leave("vendre", $"butin d’ancien contenu (profil farm de montures), iLvl {row.LevelItem.RowId}"));
                    continue;
                }
                if (best!.Kept.TryGetValue(key, out var forJobs))
                {
                    if (quantity > 1)
                        proposals.Add(Leave("vendre", $"doublon de ta meilleure pièce ({forJobs}) : un exemplaire gardé", quantity - 1, quantity - 1));
                    else
                        proposals.Add(Make("proteges", $"gardée pour {forJobs} (iLvl {row.LevelItem.RowId}, niv. {row.LevelEquip} requis)"));
                    continue;
                }
                var stored = dresser?.Contains(row.RowId) == true ? " · déjà dans la coiffeuse mirage" : armoire?.Contains(row.RowId) == true ? " · déjà dans l’armoire" : "";
                if (Rule(settings, "garder-valeur") && net is { } gearWorth && gearWorth - vendor >= settings.SeuilGarder && price!.Reliable && price.WorldVelocity >= 0.1)
                {
                    proposals.Add(Make("marche", $"pas ta meilleure pièce, mais vaut ≈ {Gil.Format(gearWorth)} au tableau des ventes contre {Gil.Format(vendor)} au PNJ{stored}"));
                    continue;
                }
                var listed = net is { } shown && shown - vendor >= settings.SeuilGarder ? $" · annoncé ≈ {Gil.Format(shown)} sans vente récente" : "";
                proposals.Add(Leave("vendre", $"pas ta meilleure pièce : {best.Better(key)} (iLvl {row.LevelItem.RowId}){stored}{listed}"));
                continue;
            }
            // Market clearly better: keep for the market board.
            if (Rule(settings, "garder-valeur") && net is { } suspicious && suspicious - vendor >= settings.SeuilGarder
                && (price!.WorldVelocity < 0.1 || !price.Reliable))
            {
                proposals.Add(Make("verifier", $"prix douteux : ≈ {Gil.Format(suspicious)} annoncé, presque aucune vente récente — vérifie avant de garder ou vendre"));
                continue;
            }
            if (Rule(settings, "garder-valeur") && net is { } better && better - vendor >= settings.SeuilGarder)
            {
                proposals.Add(Make("marche", $"vaut ≈ {Gil.Format(better)} au tableau des ventes contre {Gil.Format(vendor)} au PNJ"));
                continue;
            }
            // Duplicate gear: keep one, the others are checked by hand (glamour).
            if (Rule(settings, "doublons") && isGear && quantity > 1)
            {
                var extra = settings.GarderUnExemplaire ? quantity - 1 : quantity;
                if (extra > 0)
                    proposals.Add(Leave("verifier", $"doublon : {quantity} exemplaires dans {string.Join(", ", places)}" +
                        (settings.GarderUnExemplaire ? " (un exemplaire gardé)" : ""), extra, extra));
                continue;
            }
            // Old gear: never sold without a look (low-level gear can be precious for glamour).
            // Mount farming profile: old duty loot (extreme trials…) goes straight to the NPC list.
            if (mountFarm && isGear && data.Supplemental.HasDutySource(row.RowId) && topLevel > 0 && row.LevelEquip + settings.EcartObsolete <= topLevel)
            {
                proposals.Add(Leave("vendre", $"butin d’ancien contenu (profil farm de montures), niveau {row.LevelEquip}"));
                continue;
            }
            if (Rule(settings, "obsoletes") && isGear && topLevel > 0 && row.LevelEquip > 1 && row.LevelEquip + settings.EcartObsolete <= topLevel)
            {
                proposals.Add(Leave("verifier", $"équipement niveau {row.LevelEquip} (ton plus haut job : {topLevel}) — possible glamour, à vérifier"));
                continue;
            }
            // Low value: the NPC pays at least as much as the market (or the item cannot be sold on the market).
            // Untradable things (tickets, event items, consumables…) may be useful: always checked by hand.
            if (Rule(settings, "faible-valeur") && !isGear && net is { } market && market <= vendor)
                proposals.Add(Make("vendre", $"faible valeur : PNJ {Gil.Format(vendor)}, marché ≈ {Gil.Format(market)}"));
            else if (Rule(settings, "faible-valeur") && !isGear && !TradeGuide.IsTradable(row))
                proposals.Add(Make("verifier", $"pas vendable au tableau des ventes (peut être utile : billet, consommable, objet d’événement) · PNJ {Gil.Format(vendor)}"));
        }

        var sell = proposals.Where(proposal => proposal.Group == "vendre").OrderByDescending(proposal => proposal.VendorTotal).ToArray();
        var check = proposals.Where(proposal => proposal.Group == "verifier").OrderByDescending(proposal => proposal.VendorTotal).ToArray();
        var keepMarket = proposals.Where(proposal => proposal.Group == "marche").OrderByDescending(proposal => proposal.MarketNet).ToArray();
        var protectedItems = proposals.Where(proposal => proposal.Group == "proteges").ToArray();
        var sealsGroup = proposals.Where(proposal => proposal.Group == "sceaux").OrderByDescending(proposal => proposal.Seals).ToArray();
        var recycle = proposals.Where(proposal => proposal.Group is "vendre" or "verifier" or "sceaux" && proposal.Recycle is not null).ToArray();
        HighlightPlan.Current = settings.Surbrillance
            ? sell.Select(proposal => (proposal, Highlight.Sell)).Concat(check.Select(proposal => (proposal, Highlight.Check)))
                .Concat(sealsGroup.Select(proposal => (proposal, Highlight.Seals)))
                .GroupBy(entry => (entry.proposal.Id, entry.proposal.Hq)).ToDictionary(group => group.Key, group => group.First().Item2)
            : null;
        Interlocked.Exchange(ref HighlightPlan.ScannedAt, DateTime.UtcNow.Ticks);

        var lines = new List<string>
        {
            "Nettoyage d’inventaire — SIMULATION : rien n’est vendu, déplacé ni jeté (calculé).",
            $"Proposé à la vente au PNJ : {sell.Length} objet(s) · {sell.Sum(proposal => proposal.Slots)} place(s) libérée(s) · ≈ {Gil.Format(sell.Sum(proposal => proposal.VendorTotal))} ({marketNote}).",
        };
        lines.AddRange(sell.Take(25).Select(Describe));
        if (check.Length > 0)
        {
            lines.Add($"À vérifier toi-même ({check.Length}) · {check.Sum(proposal => proposal.Slots)} place(s) possibles · ≈ {Gil.Format(check.Sum(proposal => proposal.VendorTotal))} :");
            lines.AddRange(check.Take(15).Select(Describe));
        }
        if (sealsGroup.Length > 0)
        {
            lines.Add($"Livraison experte aux grandes compagnies ({sealsGroup.Length}) · ≈ {sealsGroup.Sum(proposal => proposal.Seals ?? 0)} sceaux (au lieu de ≈ {Gil.Format(sealsGroup.Sum(proposal => proposal.VendorTotal))} au PNJ) :");
            lines.AddRange(sealsGroup.Take(10).Select(Describe));
        }
        if (recycle.Length > 0)
            lines.Add($"Recyclables avant la vente ({recycle.Length}) : " + string.Join(" · ", recycle.Take(8).Select(proposal => $"{proposal.Name} ({proposal.Recycle})")) + ".");
        if (keepMarket.Length > 0)
        {
            lines.Add($"À garder pour le tableau des ventes ({keepMarket.Length}) · ≈ {Gil.Format(keepMarket.Sum(proposal => proposal.MarketNet ?? 0))} :");
            lines.AddRange(keepMarket.Take(10).Select(Describe));
        }
        lines.Add($"Protégés ({protectedItems.Length}) : " + string.Join(" · ", protectedItems.GroupBy(proposal => proposal.Reason)
            .OrderByDescending(group => group.Count()).Take(8).Select(group => $"{group.Key} ({group.Count()})")) + ".");
        lines.Add("Règles : " + string.Join(", ", RuleNames.Select(name => $"{name} {(Rule(settings, name) ? "oui" : "non")}")) +
                  $" · garder si le marché rapporte {Gil.Format(settings.SeuilGarder)} de plus · `nettoyage regle NOM oui|non`, `nettoyage garder ID`, `nettoyage vendre ID`, `nettoyage retirer ID`.");
        lines.Add("Vente : à faire toi-même chez un PNJ. Le plugin ne vend jamais (règles Dalamud : aucune action automatique envoyée aux serveurs du jeu).");
        if (snapshot?.GearsetItems is null)
            lines.Add("Sets d’équipement non lus : tout l’équipement reste protégé.");
        lines.Add(dresserNote);
        lines.Add(settings.Surbrillance
            ? "Surbrillance en jeu : rouge = à virer (PNJ ou sceaux de grande compagnie, voir la liste), jaune = à vérifier (inventaire, arsenal, sacoche). `nettoyage surbrillance non` pour l’enlever."
            : "Surbrillance en jeu désactivée (`nettoyage surbrillance oui`).");
        if (mountFarm)
            lines.Add("Profil « farm de montures » : le butin des anciens contenus va dans « à vendre » (`nettoyage profil normal` pour revenir).");
        lines.Add("Servants : seuls ceux ouverts pendant la session sont lus ; les objets chez un servant doivent être récupérés avant la vente.");

        return new GuideReply(true, lines)
        {
            Data = new
            {
                simulation = true,
                vendre = sell.Select(View).ToArray(),
                verifier = check.Select(View).ToArray(),
                sceaux = sealsGroup.Select(View).ToArray(),
                recycler = recycle.Select(View).ToArray(),
                marche = keepMarket.Select(View).ToArray(),
                proteges = protectedItems.Select(View).ToArray(),
                totaux = new
                {
                    placesLiberees = sell.Sum(proposal => proposal.Slots),
                    gilsPnj = Math.Round(sell.Sum(proposal => proposal.VendorTotal)),
                    placesAVerifier = check.Sum(proposal => proposal.Slots),
                    gilsAVerifier = Math.Round(check.Sum(proposal => proposal.VendorTotal)),
                    placesSceaux = sealsGroup.Sum(proposal => proposal.Slots),
                    sceaux = sealsGroup.Sum(proposal => proposal.Seals ?? 0),
                },
                regles = RuleNames.ToDictionary(name => name, name => Rule(settings, name)),
                garder = settings.Garder.Order().ToArray(),
                listeVendre = settings.Vendre.Order().ToArray(),
                seuilGarder = settings.SeuilGarder,
                modeAutomatique = false,
                surbrillance = settings.Surbrillance,
                profil = settings.Profil,
                coiffeuse = dresserNote,
                setsLus = snapshot?.GearsetItems is not null,
                prix = marketNote,
                historique = Array.Empty<object>(),
            },
        };
    }

    private static object View(Proposal proposal) => new
    {
        id = proposal.Id, nom = proposal.Name, hq = proposal.Hq, quantite = proposal.Quantity, places = proposal.Slots,
        emplacements = proposal.Places, motif = proposal.Reason, gilsPnj = Math.Round(proposal.VendorTotal),
        gilsMarche = proposal.MarketNet is { } net ? Math.Round(net) : (double?)null,
        rarete = proposal.Rarity, doublons = proposal.Copies, sceaux = proposal.Seals, recyclage = proposal.Recycle,
    };

    /// <summary>Glamour dresser and armoire: live when the game has them loaded, else the copy kept by `mirage`.</summary>
    private static (HashSet<uint>? Dresser, HashSet<uint>? Armoire, string Note) GlamourStorage(ModuleContext context, MirageSnapshot? live)
    {
        var cache = new LocalCache<MirageCacheFile>(context.StorageDirectory, "mirage", context.Character.CharacterKey, "mirage.json");
        var file = cache.Load() ?? new MirageCacheFile();
        if (live?.PrismItems is { } prism)
            (file.Prism, file.PrismReadAt) = (prism.Distinct().ToList(), context.Now);
        if (live?.CabinetItems is { } cabinet)
            (file.Cabinet, file.CabinetReadAt) = ([.. cabinet], context.Now);
        if (live?.PrismItems is not null || live?.CabinetItems is not null)
            cache.Save(file);
        var dresser = file.Prism?.ToHashSet();
        var armoire = file.Cabinet?.ToHashSet();
        var note = dresser is null
            ? "Coiffeuse mirage non lue : ouvre-la une fois en jeu pour que ses copies soient reconnues."
            : $"Coiffeuse mirage : {dresser.Count} objet(s) connus" + (armoire is null ? " · armoire non lue (ouvre-la une fois)." : $" · armoire : {armoire.Count} objet(s).");
        return (dresser, armoire, note);
    }

    private static string Describe(Proposal proposal) =>
        $"  - {proposal.Name}{(proposal.Hq ? " HQ" : "")} [#{proposal.Id}] ×{proposal.Quantity} ({string.Join(", ", proposal.Places)}) — {proposal.Reason}";

    private static bool Rule(NettoyageSettings settings, string name) => settings.Regles.GetValueOrDefault(name, true);

    /// <summary>Mount, minion, card, ornament, barding, hairstyle/emote, glasses or orchestrion roll.</summary>
    private static bool IsCollectionUnlock(GameCatalog data, Item row)
    {
        if (row.ItemUICategory.RowId == OrchestrionRollCategory)
            return true;
        var type = row.ItemAction.RowId > 0 ? row.ItemAction.ValueNullable?.Action.RowId ?? 0 : 0;
        return type is MountAction or MinionAction or CardAction or OrnamentAction or BuddyEquipAction or UnlockLinkAction or GlassesAction;
    }

    private static string CollectionState(ICharacter character, Item row) => character.ItemUnlocked(row) switch
    {
        true => "objet de collection appris (copie en trop, à vérifier toi-même)",
        false => "objet de collection pas encore appris",
        _ => "objet de collection : état d’apprentissage non lu",
    };

    // ── settings ────────────────────────────────────────────────────────────

    private GuideReply Configure(ModuleContext context, NettoyageSettings settings, string[] words)
    {
        var action = QuestGraph.Normalize(words[0]);
        string message;
        if (action is "regle" && words.Length >= 3 && RuleNames.Contains(words[1]))
        {
            var on = QuestGraph.Normalize(words[2]) is "oui" or "on" or "1";
            settings.Regles[words[1]] = on;
            message = $"Règle « {words[1]} » : {(on ? "activée" : "désactivée")}.";
        }
        else if (action is "garder" or "vendre" or "retirer" && words.Length >= 2 && uint.TryParse(words[1].TrimStart('#'), out var id)
                 && context.Data.Sheet<Item>().GetRowOrDefault(id) is { } row && !row.Name.IsEmpty)
        {
            settings.Garder.Remove(id);
            settings.Vendre.Remove(id);
            if (action == "garder")
                settings.Garder.Add(id);
            else if (action == "vendre")
                settings.Vendre.Add(id);
            message = action switch
            {
                "garder" => $"{row.Name.ExtractText()} : toujours gardé.",
                "vendre" => $"{row.Name.ExtractText()} : proposé à la vente (les protections absolues restent prioritaires).",
                _ => $"{row.Name.ExtractText()} : retiré des listes.",
            };
        }
        else if (action is "seuil" && words.Length >= 2 && int.TryParse(words[1], out var threshold) && threshold is >= 0 and <= 10_000_000)
        {
            settings.SeuilGarder = threshold;
            message = $"Garder pour le marché au-delà de {Gil.Format(threshold)} de plus qu’au PNJ.";
        }
        else if (action is "surbrillance" && words.Length >= 2)
        {
            settings.Surbrillance = QuestGraph.Normalize(words[1]) is "oui" or "on" or "1";
            if (!settings.Surbrillance)
                HighlightPlan.Current = null;
            message = settings.Surbrillance ? "Surbrillance en jeu activée (au prochain `nettoyage`)." : "Surbrillance en jeu retirée.";
        }
        else if (action is "profil" && words.Length >= 2 && QuestGraph.Normalize(words[1]) is "normal" or "montures")
        {
            settings.Profil = QuestGraph.Normalize(words[1]);
            message = settings.Profil == "montures" ? "Profil « farm de montures » : le butin des anciens contenus est proposé à la vente." : "Profil normal.";
        }
        else if (action is "diagnostic")
        {
            var plan = HighlightPlan.Current;
            var lines = new List<string> { $"Surbrillance : {(settings.Surbrillance ? "activée" : "coupée")} · plan en mémoire : {plan?.Count ?? 0} objet(s)." };
            lines.AddRange(HighlightPlan.Seen.Count == 0
                ? ["Aucune fenêtre d’inventaire dessinée depuis le chargement du plugin : ouvre l’inventaire ou l’arsenal, puis relance."]
                : HighlightPlan.Seen.OrderBy(entry => entry.Key).Select(entry => $"  {entry.Key} : {entry.Value}"));
            return new GuideReply(true, lines);
        }
        else if (action is "auto")
            return GuideReply.Error("Mode automatique indisponible : le plugin ne vend jamais à ta place (règles Dalamud). La simulation reste disponible.");
        else
            return GuideReply.Error($"Usage : nettoyage · nettoyage regle {string.Join("|", RuleNames)} oui|non · nettoyage garder|vendre|retirer ID · nettoyage seuil GILS · nettoyage surbrillance oui|non · nettoyage profil normal|montures");
        Save(context, settings);
        return new GuideReply(true, [message, "Relance `nettoyage` pour la simulation."]);
    }

    private static string? FileOf(ModuleContext context) => context.StorageDirectory is null ? null
        : Path.Combine(context.StorageDirectory, "nettoyage", (context.Character.CharacterKey is { Length: > 0 } key ? key : "inconnu") + ".json");

    private static NettoyageSettings Load(ModuleContext context)
    {
        if (FileOf(context) is not { } file)
            lock (Memory)
                return Memory.TryGetValue(context.Character.CharacterKey, out var kept) ? kept : new NettoyageSettings();
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<NettoyageSettings>(File.ReadAllText(file), Json) ?? new() : new();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    private static void Save(ModuleContext context, NettoyageSettings settings)
    {
        settings.ModeAutomatique = false;
        if (FileOf(context) is not { } file)
        {
            lock (Memory)
                Memory[context.Character.CharacterKey] = settings;
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(settings, Json));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}
