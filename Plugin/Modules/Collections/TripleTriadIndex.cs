// Triple Triad opponents (TripleTriad sheet, linked to NPCs through ENpcBase.ENpcData) and the
// cards they can give, built once.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One NPC opponent. <see cref="Rewards"/> are card ids (the possible reward items resolved to the card they unlock).</summary>
internal sealed record TriadOpponent(uint Id, uint Npc, string Name, int Fee, uint[] Fixed, uint[] Variable, uint[] Rewards,
    uint[] Quests, bool AnyQuest, string[] Rules, bool Regional, Level Level);

internal sealed class TripleTriadIndex
{
    private const uint CardActionType = 3357;
    private static readonly LanguageCache<TripleTriadIndex> Cache = new();
    internal static TripleTriadIndex For(GameCatalog data) => Cache.Get(data, static key => new TripleTriadIndex(key));

    private readonly GameCatalog data;
    internal IReadOnlyList<TriadOpponent> Opponents { get; }

    /// <summary>Card id by the item that unlocks it.</summary>
    private readonly Dictionary<uint, uint> cardOfItem = [];

    private TripleTriadIndex(GameCatalog data)
    {
        this.data = data;
        foreach (var item in data.Sheet<Item>())
            if (item.ItemAction.RowId > 0 && item.ItemAction.ValueNullable is { } action && action.Action.RowId == CardActionType && action.Data[0] > 0)
                cardOfItem[item.RowId] = action.Data[0];

        var npcByRow = data.Sheet<ENpcBase>()
            .SelectMany(npc => npc.ENpcData.Where(entry => entry.RowId > 0 && entry.Is<TripleTriad>()).Select(entry => (Row: entry.RowId, Npc: npc.RowId)))
            .GroupBy(pair => pair.Row).ToDictionary(group => group.Key, group => group.First().Npc);
        var names = data.Sheet<ENpcResident>();
        var npcIds = npcByRow.Values.ToHashSet();
        var levels = data.Sheet<Level>().Where(row => row.Territory.RowId > 0 && npcIds.Contains(row.Object.RowId)).ToLookup(row => row.Object.RowId);
        var rules = data.Sheet<TripleTriadRule>();
        var list = new List<TriadOpponent>();
        foreach (var row in data.Sheet<TripleTriad>())
        {
            if (!npcByRow.TryGetValue(row.RowId, out var npc) || names.GetRowOrDefault(npc)?.Singular.ExtractText() is not { Length: > 0 } name)
                continue;
            list.Add(new TriadOpponent(row.RowId, npc, name, row.Fee,
                [.. row.TripleTriadCardFixed.Where(card => card.RowId > 0).Select(card => card.RowId)],
                [.. row.TripleTriadCardVariable.Where(card => card.RowId > 0).Select(card => card.RowId)],
                [.. row.ItemPossibleReward.Where(item => item.RowId > 0 && cardOfItem.ContainsKey(item.RowId)).Select(item => cardOfItem[item.RowId]).Distinct()],
                [.. row.PreviousQuest.Where(quest => quest.RowId > 0).Select(quest => quest.RowId)], row.PreviousQuestJoin == 2,
                [.. row.TripleTriadRule.Where(rule => rule.RowId > 0).Select(rule => rules.GetRowOrDefault(rule.RowId)?.Name.ExtractText() ?? "").Where(text => text.Length > 0)],
                row.UsesRegionalRules, levels[npc].FirstOrDefault()));
        }
        Opponents = list;
        rewardOpponents = list.SelectMany(opponent => opponent.Rewards.Select(card => (Card: card, Opponent: opponent))).ToLookup(pair => pair.Card, pair => pair.Opponent);
    }

    private readonly ILookup<uint, TriadOpponent> rewardOpponents;

    internal IEnumerable<TriadOpponent> OpponentsRewarding(uint cardId) => rewardOpponents[cardId];

    internal string CardName(uint id) => data.Sheet<TripleTriadCard>().GetRowOrDefault(id)?.Name.ExtractText() ?? Loc.F("carte #{0}", id);

    /// <summary>"Roger — Forêt de l'est (X 21.0 · Y 18.5) · éthérite …" (the opponent's position, when known).</summary>
    internal string Where(Locator locator, TriadOpponent opponent) =>
        opponent.Level.RowId > 0 ? locator.Describe(opponent.Level, opponent.Name) ?? opponent.Name : Loc.F("{0} (position non répertoriée)", opponent.Name);

    /// <summary>How a card can be obtained, apart from the item that unlocks it: matches, packs, quests.</summary>
    internal IEnumerable<Origin> CardOrigins(uint cardId)
    {
        var locator = new Locator(data);
        foreach (var opponent in OpponentsRewarding(cardId).Take(4))
            yield return new Origin(Ease.Luck, false,
                Loc.F("victoire contre {0} (la carte fait partie des {1} récompenses possibles, tirage au sort)", Where(locator, opponent), opponent.Rewards.Length));
        var resident = data.Sheet<TripleTriadCardResident>().GetRowOrDefault(cardId);
        if (resident is { Quest.RowId: > 0 } && data.Sheet<Quest>().GetRowOrDefault(resident.Value.Quest.RowId) is { } quest && quest.RowId >= 65_536
            && quest.Reward.Any(reward => reward.RowId > 0 && cardOfItem.TryGetValue(reward.RowId, out var card) && card == cardId))
            yield return new Origin(Ease.Reward, false, Loc.F("récompense de {0}", locator.Quest(quest.RowId)));
    }
}
