// Extra structured data of the `quete` fiche: type, genre, destination, following quests, what the
// quest unlocks and its rewards. Everything is read from the French game sheets; nothing is guessed.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;
using GameAction = Lumina.Excel.Sheets.Action;

namespace GuideFFXIVTerminal;

internal sealed class QuestEnrichment
{
    internal const int MaxFollowers = 12;
    private const uint MainScenarioIcon = 3;
    private const uint BlueQuestIcon = 71140;
    private static readonly ConditionalWeakTable<GameCatalog, QuestEnrichment> Cache = [];

    private readonly GameCatalog data;
    private readonly Lumina.Data.Language language = Loc.GameLanguage;
    private readonly Lazy<ILookup<uint, uint>> followers;
    private readonly Lazy<ILookup<uint, (uint Id, string Name)>> missions;
    private readonly Lazy<ILookup<uint, (uint Id, string Name)>> shops;
    private readonly Lazy<ILookup<uint, (uint Id, string Name)>> flights;

    private QuestEnrichment(GameCatalog data)
    {
        this.data = data;
        followers = new(() => data.Graph.Quests.Values
            .SelectMany(node => node.Previous.Distinct().Select(previous => (Previous: previous, node.Id, node.Sort)))
            .OrderBy(pair => pair.Sort).ThenBy(pair => pair.Id)
            .ToLookup(pair => pair.Previous, pair => pair.Id));
        missions = new(() => data.Sheet<ContentFinderCondition>().Where(row => !row.Name.IsEmpty)
            .SelectMany(row => new[] { row.UnlockCriteria, row.UnlockCriteria2 }.Where(reference => reference.RowId > 0 && reference.Is<Quest>())
                .Select(reference => (Quest: reference.RowId, Duty: (row.RowId, row.Name.ExtractText()))))
            .Distinct().ToLookup(pair => pair.Quest, pair => pair.Duty));
        shops = new(() =>
        {
            var found = new List<(uint Quest, (uint, string))>();
            foreach (var shop in data.Sheet<SpecialShop>().Where(row => !row.Name.IsEmpty))
                foreach (var quest in shop.Item.Select(entry => entry.Quest.RowId).Append(shop.Quest.RowId).Where(id => id > 0).Distinct())
                    found.Add((quest, (shop.RowId, shop.Name.ExtractText())));
            foreach (var shop in data.Sheet<GilShop>().Where(row => !row.Name.IsEmpty && row.Quest.RowId > 0))
                found.Add((shop.Quest.RowId, (shop.RowId, shop.Name.ExtractText())));
            return found.ToLookup(pair => pair.Quest, pair => pair.Item2);
        });
        flights = new(() => data.Flights.Regions.SelectMany(region => region.Currents.Where(current => current.QuestId > 0)
            .Select(current => (current.QuestId, (current.Row.RowId, Loc.F("Vol · {0}", data.Zone(region.TerritoryIds.FirstOrDefault()) ?? Loc.T("zone inconnue"))))))
            .Distinct().ToLookup(pair => pair.QuestId, pair => pair.Item2));
    }

    /// <summary>The enrichment index of the catalog, rebuilt when the answer language changes (names come from the sheets).</summary>
    internal static QuestEnrichment For(GameCatalog data)
    {
        var enrichment = Cache.GetValue(data, key => new QuestEnrichment(key));
        if (enrichment.language == Loc.GameLanguage)
            return enrichment;
        Cache.Remove(data);
        return Cache.GetValue(data, key => new QuestEnrichment(key));
    }

    /// <summary>Quest kind in French, from the journal category and the client's quest icon.</summary>
    internal (string Type, string? Genre, string? Categorie) Kind(Quest quest)
    {
        var genre = data.Sheet<JournalGenre>().GetRowOrDefault(quest.JournalGenre.RowId);
        var category = genre?.JournalCategory.RowId ?? 0;
        var genreName = genre?.Name.ExtractText() is { Length: > 0 } name ? name : null;
        var categoryName = category > 0 ? data.Sheet<JournalCategory>().GetRowOrDefault(category)?.Name.ExtractText() is { Length: > 0 } label ? label : null : null;
        var mapIcon = data.Sheet<EventIconType>().GetRowOrDefault(quest.EventIconType.RowId)?.MapIconAvailable;
        var type = quest.EventIconType.RowId == MainScenarioIcon ? "principale"
            : category is 93 or 94 ? "job"
            : category == 95 ? "rôle"
            : category is >= 86 and <= 92 ? "classe"
            : category == 96 ? "compagnie"
            : category == 97 || quest.Festival.RowId > 0 ? "saisonnière"
            : quest.BeastTribe.RowId > 0 || category is >= 32 and <= 53 ? "tribale"
            : mapIcon == BlueQuestIcon ? "bleue"
            : "annexe";
        return (type, genreName, categoryName);
    }

    internal object? Destination(Quest quest)
    {
        var npc = quest.TargetEnd.RowId;
        var places = QuestPlaces.For(data);
        var level = places.NpcLevel(npc, quest.IssuerLocation.ValueNullable?.Territory.RowId ?? 0);
        var place = places.Place(npc, level);
        return place.Npc is null && place.Zone is null ? null : new { pnj = place.Npc, zone = place.Zone, x = place.X, y = place.Y };
    }

    internal IReadOnlyList<uint> Followers(uint id) => followers.Value[id].Distinct().ToArray();

    internal IEnumerable<object> Unlocks(Quest quest)
    {
        var seen = new HashSet<(string, uint)>();
        var found = new List<(string Type, uint Id, string? Name)>();
        if (quest.InstanceContentUnlock.RowId > 0 && data.Sheet<InstanceContent>().GetRowOrDefault(quest.InstanceContentUnlock.RowId) is { } instance)
            found.Add(("mission", instance.ContentFinderCondition.RowId, data.Sheet<ContentFinderCondition>().GetRowOrDefault(instance.ContentFinderCondition.RowId)?.Name.ExtractText()));
        found.AddRange(missions.Value[quest.RowId].Select(duty => ("mission", duty.Id, (string?)duty.Name)));
        found.AddRange(flights.Value[quest.RowId].Select(flight => ("vol", flight.Id, (string?)flight.Name)));
        if (quest.ClassJobUnlock.RowId > 0)
            found.Add(("job", quest.ClassJobUnlock.RowId, data.Sheet<ClassJob>().GetRowOrDefault(quest.ClassJobUnlock.RowId)?.Name.ExtractText()));
        if (quest.ActionReward.RowId > 0)
            found.Add(("action", quest.ActionReward.RowId, data.Sheet<GameAction>().GetRowOrDefault(quest.ActionReward.RowId)?.Name.ExtractText()));
        foreach (var general in quest.GeneralActionReward.Where(reference => reference.RowId > 0))
            found.Add(("action générale", general.RowId, data.Sheet<GeneralAction>().GetRowOrDefault(general.RowId)?.Name.ExtractText()));
        if (quest.EmoteReward.RowId > 0)
            found.Add(("emote", quest.EmoteReward.RowId, data.Sheet<Emote>().GetRowOrDefault(quest.EmoteReward.RowId)?.Name.ExtractText()));
        if (quest.OtherReward.RowId > 0)
            found.Add(("fonction", quest.OtherReward.RowId, data.Sheet<QuestRewardOther>().GetRowOrDefault(quest.OtherReward.RowId)?.Name.ExtractText()));
        found.AddRange(shops.Value[quest.RowId].Select(shop => ("boutique", shop.Id, (string?)shop.Name)));
        foreach (var (type, id, name) in found)
            if (!string.IsNullOrWhiteSpace(name) && seen.Add((type, id)))
                yield return new { type, id, nom = name };
    }

    /// <summary>
    /// Item rewards. <c>optionnel</c> is true for the choice list (OptionalItemReward) and for the class-dependent list
    /// (ItemRewardType 5, one item according to the job), false for the items every player receives.
    /// </summary>
    internal List<object> Rewards(Quest quest)
    {
        const byte ClassDependent = 5;
        var items = data.Sheet<Item>();
        var result = new List<object>();
        string? Name(uint id) => items.GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } name ? name : null;
        for (var index = 0; index < quest.Reward.Count; index++)
        {
            var reference = quest.Reward[index];
            if (reference.RowId == 0 || !reference.Is<Item>() || Name(reference.RowId) is not { } name)
                continue;
            var count = index < quest.ItemCountReward.Count ? quest.ItemCountReward[index] : (byte)0;
            result.Add(new { id = reference.RowId, nom = name, quantite = count > 0 ? (int?)count : null, optionnel = quest.ItemRewardType == ClassDependent });
        }
        for (var index = 0; index < quest.OptionalItemReward.Count; index++)
        {
            var reference = quest.OptionalItemReward[index];
            if (reference.RowId == 0 || Name(reference.RowId) is not { } name)
                continue;
            var count = index < quest.OptionalItemCountReward.Count ? quest.OptionalItemCountReward[index] : (byte)0;
            result.Add(new { id = reference.RowId, nom = name, quantite = count > 0 ? (int?)count : null, optionnel = true });
        }
        if (quest.CurrencyReward.RowId > 0 && quest.CurrencyRewardCount > 0 && Name(quest.CurrencyReward.RowId) is { } currency)
            result.Add(new { id = quest.CurrencyReward.RowId, nom = currency, quantite = (int?)quest.CurrencyRewardCount, optionnel = false });
        return result;
    }
}
