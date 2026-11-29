// Rewards of mark bills (MobHuntReward) and the vendors of their currency, for the structured data of `chasse`.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record HuntRewardData(int Experience, int Gils, int QuantiteMonnaie);
internal sealed record HuntCurrencyData(uint Id, string Nom);
internal sealed record HuntMerchantData(string? Pnj, string? Zone, double? X, double? Y, string? Etherite);

internal sealed class HuntRewards
{
    internal const int MaxMerchants = 8;

    /// <summary>
    /// The sheet gives the amount of currency but not which item it is. MobHuntReward.Expansion is the currency tier:
    /// 1 insigne allié, 2 insigne Centurio, 3 insigne de chasse. Names are always read from the French Item sheet.
    /// </summary>
    private static readonly Dictionary<uint, uint> CurrencyByTier = new() { [1] = 27, [2] = 10307, [3] = 26533 };
    private static readonly ConditionalWeakTable<GameCatalog, HuntRewards> Cache = [];

    private readonly GameCatalog data;
    private readonly Lumina.Data.Language language = Loc.GameLanguage;
    private readonly Lazy<ILookup<uint, uint>> shopNpcs;
    private readonly Lazy<ILookup<uint, uint>> shopsByCurrency;
    private readonly Dictionary<uint, HuntMerchantData[]> merchants = [];

    private HuntRewards(GameCatalog data)
    {
        this.data = data;
        shopsByCurrency = new(() => data.Sheet<SpecialShop>()
            .SelectMany(shop => shop.Item.SelectMany(entry => entry.ItemCosts).Where(cost => cost.ItemCost.RowId > 0)
                .Select(cost => cost.ItemCost.RowId).Distinct().Select(currency => (Currency: currency, Shop: shop.RowId)))
            .Where(pair => CurrencyByTier.ContainsValue(pair.Currency))
            .ToLookup(pair => pair.Currency, pair => pair.Shop));
        shopNpcs = new(() =>
        {
            var wanted = shopsByCurrency.Value.SelectMany(group => group).ToHashSet();
            return data.Sheet<ENpcBase>()
                .SelectMany(npc => npc.ENpcData.Where(entry => entry.RowId > 0 && wanted.Contains(entry.RowId) && entry.Is<SpecialShop>())
                    .Select(entry => (Shop: entry.RowId, Npc: npc.RowId)))
                .Distinct().ToLookup(pair => pair.Shop, pair => pair.Npc);
        });
    }

    /// <summary>The rewards index of the catalog, rebuilt when the answer language changes (names come from the sheets).</summary>
    internal static HuntRewards For(GameCatalog data)
    {
        var rewards = Cache.GetValue(data, key => new HuntRewards(key));
        if (rewards.language == Loc.GameLanguage)
            return rewards;
        Cache.Remove(data);
        return Cache.GetValue(data, key => new HuntRewards(key));
    }

    /// <summary>Reward row of a bill target; null when the sheet has no reward (row 0).</summary>
    internal (HuntRewardData Reward, HuntCurrencyData? Currency)? Of(uint rewardId)
    {
        if (rewardId == 0 || data.Sheet<MobHuntReward>().GetRowOrDefault(rewardId) is not { } row)
            return null;
        HuntCurrencyData? currency = null;
        if (row.CurrencyReward > 0 && CurrencyByTier.TryGetValue(row.Expansion.RowId, out var item)
            && data.Sheet<Item>().GetRowOrDefault(item)?.Name.ExtractText() is { Length: > 0 } name)
            currency = new HuntCurrencyData(item, name);
        return (new HuntRewardData((int)row.ExpReward, row.GilReward, row.CurrencyReward), currency);
    }

    /// <summary>NPCs whose shop takes the currency, with their position (shops reached through a custom talk are not listed).</summary>
    internal HuntMerchantData[] Merchants(uint currency)
    {
        lock (merchants)
        {
            if (merchants.TryGetValue(currency, out var known))
                return known;
            var places = QuestPlaces.For(data);
            var found = new List<HuntMerchantData>();
            foreach (var npc in shopsByCurrency.Value[currency].SelectMany(shop => shopNpcs.Value[shop]).Distinct().OrderBy(id => id))
            {
                var level = places.NpcLevel(npc);
                if (level is null || places.Place(npc, level) is not { Npc: not null } place)
                    continue;
                found.Add(new HuntMerchantData(place.Npc, place.Zone, place.X, place.Y, place.Etherite));
                if (found.Count >= MaxMerchants)
                    break;
            }
            return merchants[currency] = found.DistinctBy(merchant => (merchant.Pnj, merchant.Zone)).ToArray();
        }
    }
}
