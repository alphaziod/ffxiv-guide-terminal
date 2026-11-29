// `triple-triade`: cards owned and missing, opponents (where, rules, fee, possible rewards).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class TripleTriadModule : IGuideModule
{
    private const int MaxListed = 25;
    private const int MaxDetailed = 4;

    public IReadOnlyCollection<string> Modes => ["triple-triade"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var kind = CollectionCatalog.For(data).Kinds.Single(row => row.Key == "cartes");
        var index = TripleTriadIndex.For(data);
        var snapshot = context.SnapshotAs<CollectionSnapshot>();
        var owned = snapshot is not null && snapshot.Unlocked.TryGetValue(kind.Key, out var set) ? set : null;
        var query = CollectionsText.Without(request.Query, "manquants");
        var missingOnly = request.Flag("manquants") || CollectionsText.HasWord(request, "manquants");
        var locator = new Locator(data);
        var cards = data.Sheet<TripleTriadCard>();

        var lines = new List<string>();
        var cardsOwned = owned is null ? (int?)null : kind.Entries.Count(entry => owned.Contains(entry.Id));
        lines.Add(cardsOwned is { } count
            ? Loc.F("Triple Triade — {0}/{1} cartes ({2}), détecté ; {3} adversaires répertoriés (calculé).", count, kind.Entries.Count, CollectionsText.Percent(count, kind.Entries.Count), index.Opponents.Count)
            : Loc.F("Triple Triade — cartes : non lu (ouvre le jeu de cartes ou le carnet une fois ; {0} cartes obtenables, calculé) ; {1} adversaires répertoriés.", kind.Entries.Count, index.Opponents.Count));

        var opponents = query.Length == 0 ? Array.Empty<TriadOpponent>() : index.Opponents.Where(opponent => CollectionsText.Contains(opponent.Name, query)).ToArray();
        var matchedCards = query.Length == 0 ? Array.Empty<CollectionEntry>() : kind.Entries.Where(entry => CollectionsText.Contains(entry.Name, query)).ToArray();
        var data2 = new Dictionary<string, object?>();

        if (query.Length > 0 && opponents.Length == 0 && matchedCards.Length == 0)
            return GuideReply.Error(Loc.F("Aucune carte ni aucun adversaire de Triple Triade ne correspond à « {0} ».", query));

        var availability = new QuestAvailability(data, context.Character);
        foreach (var opponent in opponents.Take(opponents.Length <= MaxDetailed ? MaxDetailed : 0))
            lines.AddRange(DescribeOpponent(context, index, locator, availability, opponent, owned, cards));
        if (opponents.Length > MaxDetailed)
        {
            lines.Add(Loc.F("{0} adversaires correspondent :", opponents.Length));
            CollectionsText.AddCapped(lines, [.. opponents.Select(opponent => $"  - {opponent.Name} — {index.Where(locator, opponent)}")], MaxListed, Loc.T("précise le nom"));
        }

        if (matchedCards.Length > 0 && matchedCards.Length <= MaxDetailed * 2)
            foreach (var entry in matchedCards)
                lines.AddRange(DescribeCard(context, index, locator, entry, owned, cards));
        else if (matchedCards.Length > 0)
        {
            lines.Add(Loc.F("{0} cartes correspondent :", matchedCards.Length));
            CollectionsText.AddCapped(lines, [.. matchedCards.Select(entry => $"  - {entry.Name} — {State(owned, entry.Id)}")], MaxListed, Loc.T("précise le nom"));
        }

        if (query.Length == 0)
        {
            var missing = owned is null ? kind.Entries.ToArray() : kind.Entries.Where(entry => !owned.Contains(entry.Id)).ToArray();
            if (missingOnly)
            {
                if (owned is null)
                    lines.Add(Loc.T("Cartes manquantes impossibles à dire sans lecture ; voici où trouver les cartes (calculé)."));
                var rows = missing.Select(entry => (Entry: entry, Sources: index.OpponentsRewarding(entry.Id).ToArray(), Origins: index.CardOrigins(entry.Id).ToArray(),
                    Items: entry.Items.Length)).OrderBy(row => row.Sources.Length == 0).ThenBy(row => row.Entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                lines.Add(Loc.F("Cartes manquantes : {0}.", rows.Length));
                CollectionsText.AddCapped(lines, [.. rows.Select(row => $"  - {row.Entry.Name} — {Short(index, locator, row.Sources, row.Items)}")], MaxListed,
                    Loc.T("`triple-triade NOM` pour une carte, ou `--json`"));
            }
            else
                lines.Add(Loc.T("Détail : `triple-triade --manquants`, `triple-triade NOM_DE_CARTE`, `triple-triade NOM_DU_PNJ`."));
        }

        data2["cartes"] = new { total = kind.Entries.Count, obtenues = cardsOwned };
        data2["adversaires"] = opponents
            .Select(opponent => new { id = opponent.Id, nom = opponent.Name, mise = opponent.Fee, regles = opponent.Rules, recompenses = opponent.Rewards.Select(index.CardName).ToArray() }).ToArray();
        data2["manquantes"] = owned is null ? null : kind.Entries.Where(entry => !owned.Contains(entry.Id)).Take(500).Select(entry => new { id = entry.Id, nom = entry.Name }).ToArray();
        return new GuideReply(true, lines) { Data = data2 };
    }

    private static string Short(TripleTriadIndex index, Locator locator, TriadOpponent[] opponents, int unlockItems)
    {
        var parts = new List<string>();
        if (opponents.Length > 0)
            parts.Add(opponents.Length > 2
                ? Loc.F("récompense possible de {0} et {1} autres (tirage au sort)", string.Join(", ", opponents.Take(2).Select(opponent => opponent.Name)), opponents.Length - 2)
                : Loc.F("récompense possible de {0} (tirage au sort)", string.Join(", ", opponents.Take(2).Select(opponent => opponent.Name))));
        if (unlockItems > 0)
            parts.Add(Loc.T("objet de déblocage (`collection cartes` pour le détail)"));
        return parts.Count == 0 ? Loc.T("source non répertoriée dans les données du jeu") : string.Join(" ; ", parts);
    }

    private static string State(IReadOnlySet<uint>? owned, uint id) => owned is null ? Loc.T("état non lu") : owned.Contains(id) ? Loc.T("obtenue (détecté)") : Loc.T("manquante (détecté)");

    private static IEnumerable<string> DescribeOpponent(ModuleContext context, TripleTriadIndex index, Locator locator, QuestAvailability availability,
        TriadOpponent opponent, IReadOnlySet<uint>? owned, Lumina.Excel.ExcelSheet<TripleTriadCard> cards)
    {
        yield return index.Where(locator, opponent);
        yield return Loc.F("  Mise : {0} MGP · règles : {1}{2}.", opponent.Fee, opponent.Rules.Length == 0 ? Loc.T("non répertoriées") : string.Join(", ", opponent.Rules), opponent.Regional ? Loc.T(" (règles régionales en plus)") : "");
        if (opponent.Quests.Length > 0)
        {
            var pending = opponent.Quests.Where(quest => !context.Character.Completed(quest)).ToArray();
            var names = string.Join(opponent.AnyQuest ? Loc.T(" ou ") : Loc.T(" et "), opponent.Quests.Select(quest => context.Data.Sheet<Quest>().GetRowOrDefault(quest)?.Name.ExtractText() ?? $"#{quest}"));
            yield return Loc.F("  Condition : quête {0} — {1}.", names, pending.Length == 0 || opponent.AnyQuest && pending.Length < opponent.Quests.Length ? Loc.T("faite") : Loc.T("à faire"));
        }
        if (opponent.Fixed.Length > 0)
            yield return Loc.F("  Cartes toujours jouées : {0}.", string.Join(", ", opponent.Fixed.Select(index.CardName)));
        if (opponent.Variable.Length > 0)
            yield return Loc.F("  Cartes jouées au hasard parmi : {0}.", string.Join(", ", opponent.Variable.Select(index.CardName)));
        if (opponent.Rewards.Length > 0)
            yield return Loc.F("  Récompenses possibles (une au hasard) : {0}.", string.Join(", ", opponent.Rewards.Select(card => $"{index.CardName(card)}{(owned is null ? "" : owned.Contains(card) ? " [" + Loc.T("obtenue") + "]" : " [" + Loc.T("manquante") + "]")}")));
    }

    private static IEnumerable<string> DescribeCard(ModuleContext context, TripleTriadIndex index, Locator locator, CollectionEntry entry,
        IReadOnlySet<uint>? owned, Lumina.Excel.ExcelSheet<TripleTriadCard> cards)
    {
        var resident = context.Data.Sheet<TripleTriadCardResident>().GetRowOrDefault(entry.Id);
        var stats = resident is { } r ? (r.TripleTriadCardRarity.RowId > 1
            ? Loc.F(" · {0}/{1}/{2}/{3} (haut/droite/bas/gauche) · {4} étoiles", r.Top, r.Right, r.Bottom, r.Left, r.TripleTriadCardRarity.RowId)
            : Loc.F(" · {0}/{1}/{2}/{3} (haut/droite/bas/gauche) · {4} étoile", r.Top, r.Right, r.Bottom, r.Left, r.TripleTriadCardRarity.RowId)) : "";
        yield return $"{entry.Name} — {State(owned, entry.Id)}{stats}";
        if (owned?.Contains(entry.Id) == true)
            yield break;
        var origins = OriginIndex.For(context.Data);
        var availability = new QuestAvailability(context.Data, context.Character);
        var all = entry.Items.SelectMany(item => origins.Of(item, context.Character, locator, availability)).Concat(index.CardOrigins(entry.Id))
            .OrderBy(origin => origin.Ease).ToList();
        if (all.Count == 0)
            all.Add(new Origin(Ease.Unknown, false, Loc.T("source non répertoriée dans les données du jeu")));
        foreach (var origin in all.Take(5))
            yield return $"  {Origin.Label(origin.Ease)} : {origin.Text}";
    }
}
