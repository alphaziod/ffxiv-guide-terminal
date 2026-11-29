// `mage-bleu`: Blue Mage spells learned and missing, and where to learn them.
//
// AozActionTransient.LocationKey tells what Location points to (checked on every spell against the
// descriptions and the duty names): 1 = PlaceName (zone), 4 = ContentFinderCondition (duty). Other
// keys carry no location: only the description (« Sort utilisé par … ») names the monster.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Learned Blue Mage spells, by AozAction row id (null = not read).</summary>
internal sealed record BlueMageSnapshot(IReadOnlySet<uint>? Learned);

internal sealed record BlueSpell(uint Id, int Number, string Name, int Rank, string Traits, string Monster, string? Duty, uint DutyId, string? Zone, uint[] Quests);

internal sealed class BlueSpellCatalog
{
    private const byte KeyZone = 1, KeyDuty = 4;
    private static readonly LanguageCache<BlueSpellCatalog> Cache = new();
    internal static BlueSpellCatalog For(GameCatalog data) => Cache.Get(data, static key => new BlueSpellCatalog(key));

    internal IReadOnlyList<BlueSpell> All { get; }

    private BlueSpellCatalog(GameCatalog data)
    {
        var actions = data.Sheet<Lumina.Excel.Sheets.Action>();
        var transients = data.Sheet<AozActionTransient>();
        var duties = data.Sheet<ContentFinderCondition>();
        var list = new List<BlueSpell>();
        foreach (var row in data.Sheet<AozAction>().Where(row => row.RowId > 0 && row.Action.RowId > 0))
        {
            var name = actions.GetRowOrDefault(row.Action.RowId)?.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name) || transients.GetRowOrDefault(row.RowId) is not { } transient)
                continue;
            string? duty = null, zone = null;
            uint dutyId = 0;
            if (transient.LocationKey == KeyDuty && duties.GetRowOrDefault(transient.Location.RowId) is { } found && !found.Name.IsEmpty)
            {
                duty = found.Name.ExtractText();
                dutyId = found.RowId;
            }
            else if (transient.LocationKey == KeyZone)
                zone = data.Place(transient.Location.RowId);
            var description = transient.Description.ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            var traits = string.Join(" · ", transient.Stats.ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()));
            list.Add(new BlueSpell(row.RowId, transient.Number, name, row.Rank, traits, description, duty, dutyId, zone,
                [.. new[] { transient.RequiredForQuest.RowId, transient.PreviousQuest.RowId }.Where(id => id > 0)]));
        }
        All = [.. list.OrderBy(spell => spell.Number)];
    }
}

internal sealed partial class BlueMageModule : IGuideModule
{
    private const int MaxListed = 25;

    public IReadOnlyCollection<string> Modes => ["mage-bleu"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var spells = BlueSpellCatalog.For(context.Data).All;
        var learned = context.SnapshotAs<BlueMageSnapshot>()?.Learned;
        var query = CollectionsText.Without(request.Query, "manquants");
        var onlyMissing = request.Flag("manquants") || CollectionsText.HasWord(request, "manquants");
        var count = learned is null ? (int?)null : spells.Count(spell => learned.Contains(spell.Id));
        var lines = new List<string>
        {
            count is { } n
                ? Loc.F("Mage bleu — {0}/{1} sorts appris ({2}), détecté.", n, spells.Count, CollectionsText.Percent(n, spells.Count))
                : Loc.F("Mage bleu — non lu : le jeu n’a pas donné la liste des sorts appris ({0} sorts dans les données, calculé ; ouvre le carnet des sorts de mage bleu une fois).", spells.Count),
        };

        IEnumerable<BlueSpell> scope = spells;
        if (query.Length > 0)
        {
            var found = spells.Where(spell => CollectionsText.Contains(spell.Name, query) || CollectionsText.Contains(spell.Monster, query)
                || spell.Duty is not null && CollectionsText.Contains(spell.Duty, query) || spell.Zone is not null && CollectionsText.Contains(spell.Zone, query)).ToArray();
            if (found.Length == 0)
                return GuideReply.Error(Loc.F("Aucun sort de mage bleu ne correspond à « {0} » (nom, monstre, mission ou zone).", query));
            scope = found;
            lines.Add(found.Length > 1 ? Loc.F("{0} sorts pour « {1} » :", found.Length, query) : Loc.F("1 sort pour « {0} » :", query));
        }
        else if (learned is not null)
            lines.Add(Loc.F("Par rang : {0}.", string.Join(" · ", spells.GroupBy(spell => spell.Rank).OrderBy(group => group.Key)
                .Select(group => $"{new string('★', group.Key)} {group.Count(spell => learned.Contains(spell.Id))}/{group.Count()}"))));

        var show = onlyMissing && learned is not null ? scope.Where(spell => !learned.Contains(spell.Id)).ToArray() : scope.ToArray();
        if (onlyMissing && learned is null)
            lines.Add(Loc.T("Impossible de dire ce qui manque sans cette lecture ; voici les sorts (calculé)."));
        if (query.Length > 0 || onlyMissing)
        {
            var detailed = show.Length <= 6;
            if (show.Length == 0)
                lines.Add(onlyMissing ? Loc.T("Rien ne manque : tous les sorts sont appris.") : Loc.T("Aucun sort à afficher."));
            else
                CollectionsText.AddCapped(lines, [.. show.SelectMany(spell => Describe(context, spell, learned, detailed))], detailed ? MaxListed * 2 : MaxListed, Loc.T("précise le sort, le monstre ou la mission"));
        }
        else
            lines.Add(Loc.T("Détail : `mage-bleu --manquants`, `mage-bleu NOM_DU_SORT`, `mage-bleu MONSTRE_OU_MISSION`."));

        return new GuideReply(true, lines)
        {
            Data = new
            {
                lu = learned is not null, total = spells.Count, appris = count,
                pourcentage = count is { } c && spells.Count > 0 ? Math.Round(100d * c / spells.Count, 1) : (double?)null,
                sorts = show.Take(200).Select(spell => new { id = spell.Id, numero = spell.Number, nom = spell.Name, rang = spell.Rank, appris = learned?.Contains(spell.Id), source = spell.Monster, mission = spell.Duty, zone = spell.Zone }).ToArray(),
            },
        };
    }

    private static IEnumerable<string> Describe(ModuleContext context, BlueSpell spell, IReadOnlySet<uint>? learned, bool detailed)
    {
        var state = learned is null ? Loc.T("état non lu") : learned.Contains(spell.Id) ? Loc.T("appris") : Loc.T("manquant");
        var where = spell.Duty is not null ? Loc.F("mission « {0} »", spell.Duty) : spell.Zone is not null ? Loc.F("zone {0}", spell.Zone) : Loc.T("lieu non précisé dans les données");
        var duty = spell.DutyId > 0 && context.Data.Sheet<ContentFinderCondition>().GetRowOrDefault(spell.DutyId) is { } row ? context.Character.DutyUnlocked(row) : null;
        var dutyState = duty switch { true => Loc.T(" (débloquée)"), false => Loc.T(" (à débloquer)"), _ => "" };
        if (!detailed)
        {
            yield return Loc.F("  - n°{0} {1} [{2}] — {3} · {4} · {5}", spell.Number, spell.Name, state, new string('★', spell.Rank), spell.Monster, where);
            yield break;
        }
        yield return Loc.F("  - n°{0} {1} [{2}] — {3}", spell.Number, spell.Name, state, new string('★', spell.Rank));
        yield return Loc.F("      Source : {0}", spell.Monster);
        yield return Loc.F("      Où : {0}{1}", where, dutyState);
        if (spell.Traits.Length > 0)
            yield return $"      {spell.Traits}";
        foreach (var quest in spell.Quests)
            if (context.Data.Sheet<Quest>().GetRowOrDefault(quest)?.Name.ExtractText() is { Length: > 0 } name)
                yield return Loc.F("      Quête liée : {0} — {1} (détecté).", name, context.Character.Completed(quest) ? Loc.T("faite") : Loc.T("à faire"));
    }
}
