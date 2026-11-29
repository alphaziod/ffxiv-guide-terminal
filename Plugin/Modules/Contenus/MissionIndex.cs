// `mission`: indexes built once from the game sheets (duty → unlock quest, NPC support, roulettes).
//
// Quest → duty links that the client data really contains (nothing else is guessed):
//   * ContentFinderCondition.UnlockType == 1: UnlockCriteria is the unlock quest;
//   * Quest.InstanceContentUnlock: the InstanceContent the quest opens, matched with the duty whose
//     ContentLinkType is 1 (instance) and whose Content is that InstanceContent.
// Most dungeons, trials and raids have neither: their unlock quest is then reported as not derivable.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Kind of NPC support a duty offers (DawnContent rows 1-199 = story companions, 200+ = duty support).</summary>
internal enum NpcSupport { None, Companions, DutySupport }

internal sealed class MissionIndex
{
    /// <summary>One index per answer language: duty and roulette names follow the language of the sheets.</summary>
    private static readonly ConditionalWeakTable<GameCatalog, Dictionary<string, MissionIndex>> Cache = new();

    internal static MissionIndex For(GameCatalog data)
    {
        var perLanguage = Cache.GetValue(data, _ => []);
        lock (perLanguage)
        {
            if (!perLanguage.TryGetValue(Loc.Lang, out var index))
                perLanguage[Loc.Lang] = index = new MissionIndex(data);
            return index;
        }
    }

    private const byte QuestUnlock = 1;
    private const byte InstanceLink = 1;
    private const uint FirstDutySupportRow = 200;

    /// <summary>Duty types where NPC support exists in the game (dungeons, trials, raids, chaotic and fatal raids, special dungeons).</summary>
    private static readonly uint[] SupportTypes = [2, 4, 5, 28, 30, 37];

    internal IReadOnlyList<ContentFinderCondition> Duties { get; }
    private readonly Dictionary<uint, uint[]> unlockQuests;
    private readonly Dictionary<uint, NpcSupport> support;
    private readonly Dictionary<uint, string[]> roulettes;
    private readonly Dictionary<uint, ContentFinderCondition> byId;

    private MissionIndex(GameCatalog data)
    {
        Duties = data.Sheet<ContentFinderCondition>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        byId = Duties.ToDictionary(row => row.RowId);

        var byInstance = Duties.Where(row => row.ContentLinkType == InstanceLink && row.Content.RowId > 0)
            .ToLookup(row => row.Content.RowId, row => row.RowId);
        var links = new List<(uint Duty, uint Quest)>();
        foreach (var duty in Duties.Where(row => row.UnlockType == QuestUnlock && row.UnlockCriteria.RowId > 0))
            links.Add((duty.RowId, duty.UnlockCriteria.RowId));
        foreach (var quest in data.Sheet<Quest>().Where(row => row.RowId >= 65_536 && row.InstanceContentUnlock.RowId > 0))
            foreach (var duty in byInstance[quest.InstanceContentUnlock.RowId])
                links.Add((duty, quest.RowId));
        unlockQuests = links.Distinct().GroupBy(link => link.Duty)
            .ToDictionary(group => group.Key, group => group.Select(link => link.Quest).Order().ToArray());

        support = [];
        foreach (var row in data.Sheet<DawnContent>().Where(row => row.RowId > 0 && row.Content.RowId > 0))
            support[row.Content.RowId] = row.RowId >= FirstDutySupportRow ? NpcSupport.DutySupport : NpcSupport.Companions;

        var names = data.Sheet<ContentRoulette>();
        roulettes = Duties.Select(duty => (Duty: duty.RowId, Names: ActivityCatalog.RouletteDuties
                .Where(roulette => roulette.Value(duty) && names.GetRowOrDefault(roulette.Key) is { Name.IsEmpty: false })
                .OrderBy(roulette => roulette.Key).Select(roulette => names.GetRow(roulette.Key).Name.ExtractText()).ToArray()))
            .Where(entry => entry.Names.Length > 0).ToDictionary(entry => entry.Duty, entry => entry.Names);
    }

    internal ContentFinderCondition? Duty(uint id) => byId.GetValueOrDefault(id) is { } row ? row : null;

    /// <summary>Unlock quests derivable from the data (empty when the data does not link one).</summary>
    internal uint[] UnlockQuests(uint dutyId) => unlockQuests.GetValueOrDefault(dutyId) ?? [];

    internal IEnumerable<(uint Duty, uint Quest)> AllUnlockLinks => unlockQuests.SelectMany(entry => entry.Value.Select(quest => (entry.Key, quest)));

    /// <summary>NPC support of a duty (None when the DawnContent sheet does not list it).</summary>
    internal NpcSupport Support(uint dutyId) => support.GetValueOrDefault(dutyId);

    internal static bool CanHaveSupport(ContentFinderCondition duty) => SupportTypes.Contains(duty.ContentType.RowId);

    internal string[] Roulettes(uint dutyId) => roulettes.GetValueOrDefault(dutyId) ?? [];
}
