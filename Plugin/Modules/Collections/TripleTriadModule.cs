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
            ? $"Triple Triade — {count}/{kind.Entries.Count} cartes ({CollectionsText.Percent(count, kind.Entries.Count)}), détecté ; {index.Opponents.Count} adversaires répertoriés (calculé)."
            : $"Triple Triade — cartes : non lu (ouvre le jeu de cartes ou le carnet une fois ; {kind.Entries.Count} cartes obtenables, calculé) ; {index.Opponents.Count} adversaires répertoriés.");

        var opponents = query.Length == 0 ? Array.Empty<TriadOpponent>() : index.Opponents.Where(opponent => CollectionsText.Contains(opponent.Name, query)).ToArray();
        var matchedCards = query.Length == 0 ? Array.Empty<CollectionEntry>() : kind.Entries.Where(entry => CollectionsText.Contains(entry.Name, query)).ToArray();
        var data2 = new Dictionary<string, object?>();

        if (query.Length > 0 && opponents.Length == 0 && matchedCards.Length == 0)
            return GuideReply.Error($"Aucune carte ni aucun adversaire de Triple Triade ne correspond à « {query} ».");

        var availability = new QuestAvailability(data, context.Character);
        foreach (var opponent in opponents.Take(opponents.Length <= MaxDetailed ? MaxDetailed : 0))
            lines.AddRange(DescribeOpponent(context, index, locator, availability, opponent, owned, cards));
        if (opponents.Length > MaxDetailed)
        {
            lines.Add($"{opponents.Length} adversaires correspondent :");
            CollectionsText.AddCapped(lines, [.. opponents.Select(opponent => $"  - {opponent.Name} — {index.Where(locator, opponent)}")], MaxListed, "précise le nom");
        }

        if (matchedCards.Length > 0 && matchedCards.Length <= MaxDetailed * 2)
            foreach (var entry in matchedCards)
                lines.AddRange(DescribeCard(context, index, locator, entry, owned, cards));
        else if (matchedCards.Length > 0)
        {
            lines.Add($"{matchedCards.Length} cartes correspondent :");
            CollectionsText.AddCapped(lines, [.. matchedCards.Select(entry => $"  - {entry.Name} — {State(owned, entry.Id)}")], MaxListed, "précise le nom");
        }

        if (query.Length == 0)
        {
            var missing = owned is null ? kind.Entries.ToArray() : kind.Entries.Where(entry => !owned.Contains(entry.Id)).ToArray();
            if (missingOnly)
            {
                if (owned is null)
                    lines.Add("Cartes manquantes impossibles à dire sans lecture ; voici où trouver les cartes (calculé).");
                var rows = missing.Select(entry => (Entry: entry, Sources: index.OpponentsRewarding(entry.Id).ToArray(), Origins: index.CardOrigins(entry.Id).ToArray(),
                    Items: entry.Items.Length)).OrderBy(row => row.Sources.Length == 0).ThenBy(row => row.Entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                lines.Add($"Cartes manquantes : {rows.Length}.");
                CollectionsText.AddCapped(lines, [.. rows.Select(row => $"  - {row.Entry.Name} — {Short(index, locator, row.Sources, row.Items)}")], MaxListed,
                    "`triple-triade NOM` pour une carte, ou `--json`");
            }
            else
                lines.Add("Détail : `triple-triade --manquants`, `triple-triade NOM_DE_CARTE`, `triple-triade NOM_DU_PNJ`.");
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
            parts.Add($"récompense possible de {string.Join(", ", opponents.Take(2).Select(opponent => opponent.Name))}{(opponents.Length > 2 ? $" et {opponents.Length - 2} autres" : "")} (tirage au sort)");
        if (unlockItems > 0)
            parts.Add("objet de déblocage (`collection cartes` pour le détail)");
        return parts.Count == 0 ? "source non répertoriée dans les données du jeu" : string.Join(" ; ", parts);
    }

    private static string State(IReadOnlySet<uint>? owned, uint id) => owned is null ? "état non lu" : owned.Contains(id) ? "obtenue (détecté)" : "manquante (détecté)";

    private static IEnumerable<string> DescribeOpponent(ModuleContext context, TripleTriadIndex index, Locator locator, QuestAvailability availability,
        TriadOpponent opponent, IReadOnlySet<uint>? owned, Lumina.Excel.ExcelSheet<TripleTriadCard> cards)
    {
        yield return $"{opponent.Name} — {index.Where(locator, opponent)}";
        yield return $"  Mise : {opponent.Fee} MGP · règles : {(opponent.Rules.Length == 0 ? "non répertoriées" : string.Join(", ", opponent.Rules))}{(opponent.Regional ? " (règles régionales en plus)" : "")}.";
        if (opponent.Quests.Length > 0)
        {
            var pending = opponent.Quests.Where(quest => !context.Character.Completed(quest)).ToArray();
            var names = string.Join(opponent.AnyQuest ? " ou " : " et ", opponent.Quests.Select(quest => context.Data.Sheet<Quest>().GetRowOrDefault(quest)?.Name.ExtractText() ?? $"#{quest}"));
            yield return $"  Condition : quête {names} — {(pending.Length == 0 || opponent.AnyQuest && pending.Length < opponent.Quests.Length ? "faite" : "à faire")}.";
        }
        if (opponent.Fixed.Length > 0)
            yield return $"  Cartes toujours jouées : {string.Join(", ", opponent.Fixed.Select(index.CardName))}.";
        if (opponent.Variable.Length > 0)
            yield return $"  Cartes jouées au hasard parmi : {string.Join(", ", opponent.Variable.Select(index.CardName))}.";
        if (opponent.Rewards.Length > 0)
            yield return $"  Récompenses possibles (une au hasard) : {string.Join(", ", opponent.Rewards.Select(card => $"{index.CardName(card)}{(owned is null ? "" : owned.Contains(card) ? " [obtenue]" : " [manquante]")}"))}.";
    }

    private static IEnumerable<string> DescribeCard(ModuleContext context, TripleTriadIndex index, Locator locator, CollectionEntry entry,
        IReadOnlySet<uint>? owned, Lumina.Excel.ExcelSheet<TripleTriadCard> cards)
    {
        var resident = context.Data.Sheet<TripleTriadCardResident>().GetRowOrDefault(entry.Id);
        var stats = resident is { } r ? $" · {r.Top}/{r.Right}/{r.Bottom}/{r.Left} (haut/droite/bas/gauche) · {r.TripleTriadCardRarity.RowId} étoile{(r.TripleTriadCardRarity.RowId > 1 ? "s" : "")}" : "";
        yield return $"{entry.Name} — {State(owned, entry.Id)}{stats}";
        if (owned?.Contains(entry.Id) == true)
            yield break;
        var origins = OriginIndex.For(context.Data);
        var availability = new QuestAvailability(context.Data, context.Character);
        var all = entry.Items.SelectMany(item => origins.Of(item, context.Character, locator, availability)).Concat(index.CardOrigins(entry.Id))
            .OrderBy(origin => origin.Ease).ToList();
        if (all.Count == 0)
            all.Add(new Origin(Ease.Unknown, false, "source non répertoriée dans les données du jeu"));
        foreach (var origin in all.Take(5))
            yield return $"  {Origin.Label(origin.Ease)} : {origin.Text}";
    }
}
