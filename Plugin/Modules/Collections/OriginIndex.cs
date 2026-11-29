// Where the item that unlocks a collection element comes from, and how certain that is.
//
// Difficulty (best origin wins):
//   Buy     « garanti à l’achat »      a vendor sells it (gil, or a currency exchange) or it sits on the market board
//   Reward  « récompense garantie »    quest or achievement reward
//   Luck    « dépend de la chance »    duty loot, gathering, fishing, Triple Triade match
//   Unknown « inconnue »               no source found in the game data

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal enum Ease { Buy, Reward, Luck, Unknown }

/// <param name="Easy">Direct purchase for gil, or a quest the character can start now (used by --facile).</param>
/// <param name="Solo">True: doable alone (gil purchase, quest reward, market board, fishing, gathering). False: group
/// content (duty drops). Null: depends on how the currency or achievement is earned, so never counted as solo.</param>
internal sealed record Origin(Ease Ease, bool Easy, string Text, MapPin? Pin = null, bool? Solo = null)
{
    /// <summary>The category in French: it stays French in the data of the answer (the terminal compares it).</summary>
    internal static string FrenchLabel(Ease ease) => ease switch
    {
        Ease.Buy => "garanti à l’achat",
        Ease.Reward => "récompense garantie",
        Ease.Luck => "dépend de la chance",
        _ => "inconnue",
    };

    internal static string Label(Ease ease) => ease switch
    {
        Ease.Buy => Loc.T("garanti à l’achat"),
        Ease.Reward => Loc.T("récompense garantie"),
        Ease.Luck => Loc.T("dépend de la chance"),
        _ => Loc.T("inconnue"),
    };
}

internal sealed class OriginIndex
{
    private static readonly LanguageCache<OriginIndex> Cache = new();
    internal static OriginIndex For(GameCatalog data) => Cache.Get(data, static key => new OriginIndex(key));

    private const byte TomestoneCurrency = 16;
    private readonly GameCatalog data;

    /// <summary>Currency exchanges: received item -> (shop id, shop name, cost text, quest required).</summary>
    private readonly ILookup<uint, (uint Shop, string Cost, uint Quest)> exchanges;
    private readonly ILookup<uint, uint> npcsBySpecialShop;
    private readonly ILookup<uint, Level> npcLevels;

    private OriginIndex(GameCatalog data)
    {
        this.data = data;
        var tomestones = data.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0 && row.Tomestones.RowId > 0)
            .GroupBy(row => row.Tomestones.RowId).ToDictionary(group => group.Key, group => group.First().Item.RowId);
        var items = data.Sheet<Item>();
        var list = new List<(uint Item, (uint Shop, string Cost, uint Quest) Offer)>();
        foreach (var shop in data.Sheet<SpecialShop>())
            foreach (var entry in shop.Item)
            {
                var costs = entry.ItemCosts.Where(cost => cost.ItemCost.RowId > 0 && cost.CurrencyCost > 0).Select(cost =>
                {
                    var id = cost.ItemCost.RowId;
                    if (shop.UseCurrencyType == TomestoneCurrency && id < 10)
                        id = tomestones.GetValueOrDefault(id);
                    var name = id == 0 ? null : items.GetRowOrDefault(id)?.Name.ExtractText();
                    return string.IsNullOrWhiteSpace(name) ? null : $"{CollectionsText.Count(cost.CurrencyCost)} × {name}";
                }).ToArray();
                // A cost we cannot name would be a made-up price: skip the offer instead.
                if (costs.Length == 0 || costs.Any(cost => cost is null))
                    continue;
                var text = string.Join(" + ", costs);
                var quest = Math.Max(entry.Quest.RowId, shop.Quest.RowId);
                foreach (var received in entry.ReceiveItems.Where(get => get.Item.RowId > 0))
                    list.Add((received.Item.RowId, (shop.RowId, text, quest)));
            }
        exchanges = list.Distinct().ToLookup(pair => pair.Item, pair => pair.Offer);
        var shopIds = exchanges.SelectMany(group => group.Select(offer => offer.Shop)).ToHashSet();
        npcsBySpecialShop = data.Sheet<ENpcBase>()
            .SelectMany(npc => npc.ENpcData.Where(entry => entry.RowId > 0 && shopIds.Contains(entry.RowId) && entry.Is<SpecialShop>())
                .Select(entry => (Shop: entry.RowId, Npc: npc.RowId)))
            .Distinct().ToLookup(pair => pair.Shop, pair => pair.Npc);
        var npcIds = npcsBySpecialShop.SelectMany(group => group).ToHashSet();
        npcLevels = data.Sheet<Level>().Where(row => npcIds.Contains(row.Object.RowId) && row.Territory.RowId > 0).ToLookup(row => row.Object.RowId);
    }

    /// <summary>All known origins of an item, best first.</summary>
    internal IReadOnlyList<Origin> Of(uint itemId, ICharacter character, Locator locator, QuestAvailability availability)
    {
        var origins = new List<Origin>();
        var index = data.Sources;
        var item = data.Sheet<Item>().GetRowOrDefault(itemId);
        var npcNames = data.Sheet<ENpcResident>();

        // Gil vendors.
        if (index.ShopItems.Contains(itemId))
        {
            var rows = index.ShopItems[itemId];
            var price = item is { } found ? CollectionsText.Count(found.PriceMid) : "?";
            var vendors = new List<string>();
            MapPin? pin = null;
            var openNow = false;
            foreach (var shop in rows.Select(row => row.RowId).Distinct())
            {
                var required = Math.Max(data.Sheet<GilShop>().GetRowOrDefault(shop)?.Quest.RowId ?? 0, rows.Where(row => row.RowId == shop).SelectMany(row => row.QuestRequired).Select(quest => quest.RowId).DefaultIfEmpty(0u).Max());
                if (required == 0 || character.Completed(required))
                    openNow = true;
                foreach (var npc in index.NpcsByShop[shop].Distinct())
                {
                    var name = npcNames.GetRowOrDefault(npc)?.Singular.ExtractText();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    var level = index.NpcLevels[npc].FirstOrDefault();
                    vendors.Add(level.RowId > 0 ? locator.Describe(level, name) ?? name : name);
                    pin ??= level.RowId > 0 ? data.Pin(level, Loc.F("Vendeur {0}", name)) with { Icon = MapIcons.Vendor } : null;
                }
            }
            var where = vendors.Count == 0 ? Loc.T("vendeur non localisé dans les données") : string.Join(" ; ", vendors.Distinct().Take(2));
            origins.Add(new Origin(Ease.Buy, openNow, openNow ? Loc.F("achat {0} gils — {1}", price, where) : Loc.F("achat {0} gils — {1} (quête de déblocage de la boutique à faire)", price, where), pin, Solo: true));
        }

        // Currency exchanges.
        foreach (var group in exchanges[itemId].GroupBy(offer => offer.Shop).Take(3))
        {
            var offer = group.First();
            var shopRow = data.Sheet<SpecialShop>().GetRowOrDefault(group.Key);
            var shopName = shopRow?.Name.ExtractText();
            var seasonal = shopRow is { RequiredFestival.RowId: > 0 } ? Loc.T(" (boutique d’événement saisonnier : disponibilité actuelle non lue)") : "";
            var npc = npcsBySpecialShop[group.Key].Select(id => (Id: id, Name: npcNames.GetRowOrDefault(id)?.Singular.ExtractText()))
                .FirstOrDefault(entry => !string.IsNullOrWhiteSpace(entry.Name));
            var where = "";
            if (npc.Name is not null)
            {
                var level = npcLevels[npc.Id].FirstOrDefault();
                where = " — " + (level.RowId > 0 ? locator.Describe(level, npc.Name) ?? npc.Name : npc.Name);
            }
            else if (!string.IsNullOrWhiteSpace(shopName))
                where = $" — {shopName}";
            var locked = offer.Quest > 0 && !character.Completed(offer.Quest) ? Loc.T(" (déblocage par une quête)") : "";
            origins.Add(new Origin(Ease.Buy, false, Loc.F("échange {0}", offer.Cost) + where + locked + seasonal));
        }

        // Quest and achievement rewards.
        foreach (var quest in index.QuestRewards[itemId].Distinct().Take(4))
        {
            if (data.Sheet<Quest>().GetRowOrDefault(quest) is not { } row)
                continue;
            var access = availability.Check(row);
            if (access.Excluded)
                continue;
            var done = character.Completed(quest);
            var easy = !done && access.Blockers.Length == 0 && access.Unknowns.Length == 0;
            origins.Add(new Origin(Ease.Reward, easy, Loc.F("récompense de {0}", locator.Quest(quest)) + (done ? Loc.T(" (déjà faite)") : easy ? Loc.T(" (accessible)") : ""), Solo: true));
        }
        foreach (var achievement in index.AchievementRewards[itemId].Distinct().Take(3))
            if (data.Sheet<Achievement>().GetRowOrDefault(achievement)?.Name.ExtractText() is { Length: > 0 } name)
                origins.Add(new Origin(Ease.Reward, false, Loc.F("récompense du haut fait « {0} »", name)));

        // Random sources.
        var supplemental = data.Supplemental;
        if (supplemental.HasDutySource(itemId))
            foreach (var line in supplemental.ItemSources(data, itemId).Where(line => !line.StartsWith(Loc.T("Source de ces données"), StringComparison.Ordinal)).Take(2))
                origins.Add(new Origin(Ease.Luck, false, line, Solo: false));
        foreach (var spot in index.FishingSpots[itemId].Take(2))
            origins.Add(new Origin(Ease.Luck, false, Loc.F("pêche : {0}", GameCatalog.Join(data.Zone(spot.TerritoryType.RowId), data.Place(spot.PlaceName.RowId))), Solo: true));
        if (index.BasesByItem.Contains(itemId))
            origins.Add(new Origin(Ease.Luck, false, Loc.T("récolte (voir `objet` pour les points)"), Solo: true));

        if (item is { IsUntradable: false, ItemSearchCategory.RowId: > 0 })
            origins.Add(new Origin(Ease.Buy, false, Loc.T("tableau des ventes (prix non lu)"), Solo: true));
        return [.. origins.OrderBy(origin => origin.Ease).ThenByDescending(origin => origin.Easy)];
    }
}
