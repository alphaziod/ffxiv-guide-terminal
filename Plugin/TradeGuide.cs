// `vente` and `transfo` commands: what is worth selling on the market board, and what is
// worth crafting first. Prices come from Universalis for the player's home world.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class TradeGuide(GameCatalog data, ICharacter character, IMarket? market)
{
    /// <summary>Below this many sales per day, an item is "profitable but slow".</summary>
    private const double MinimumVelocity = 0.3;
    private const int MaxListedSales = 25;

    /// <summary>The value of one owned stack on the market and at an NPC.</summary>
    private sealed record Estimate(Holding Holding, MarketPrice? Price, double? Net, double Vendor);

    internal static bool IsTradable(Item item) => !item.IsUntradable && item.ItemSearchCategory.RowId != 0;

    private (double Rate, string? City)? tax;

    /// <summary>This week's lowest retainer-city tax on the home world.</summary>
    private (double Rate, string? City) Tax => tax ??= market!.TaxRate(character.HomeWorldId);

    private string ShortTaxText => Loc.F("taxe de {0} %", Gil.Rate(Tax.Rate * 100));

    private string TaxText => Tax.City is { } city
        ? Loc.F("taxe de {0} % déduite (servant à {1}, la ville la moins taxée cette semaine)", Gil.Rate(Tax.Rate * 100), city)
        : Loc.F("taxe de {0} % déduite", Gil.Rate(Tax.Rate * 100));

    internal GuideReply Sell(int minimumGain)
    {
        if (Unavailable() is { } error)
            return error;

        var holdings = OwnedStacks(byQuality: true);
        // Equipment is never offered here: this command does not know the gear sets, the best piece per class or the
        // unlearned collection items. `nettoyage` carries those protections and decides for gear.
        var tradable = holdings.Where(holding => IsTradable(holding.Row) && holding.Row.EquipSlotCategory.RowId == 0).ToArray();
        var gearSkipped = holdings.Count(holding => IsTradable(holding.Row) && holding.Row.EquipSlotCategory.RowId != 0);
        if (tradable.Length == 0)
            return GuideReply.Output(Loc.T("Aucun objet échangeable au tableau des ventes dans les sacs, l’arsenal et les sacoches lus."));
        if (FetchPrices(tradable.Select(holding => holding.ItemId)) is not { } prices)
            return MarketDown();

        var all = tradable.Select(holding => EstimateOf(holding, prices, Tax.Rate)).ToArray();
        var doubtful = all.Where(entry => entry.Price is { Reliable: false }).ToArray();
        var estimates = all.Except(doubtful).ToArray();
        var worthIt = estimates.Where(entry => entry.Net - entry.Vendor >= minimumGain).ToArray();
        var good = worthIt.Where(entry => entry.Price!.WorldVelocity >= MinimumVelocity).OrderByDescending(entry => entry.Net).ToArray();
        var slow = worthIt.Where(entry => entry.Price!.WorldVelocity < MinimumVelocity).OrderByDescending(entry => entry.Net).ToArray();
        var small = estimates.Where(entry => entry.Net is { } net && net - entry.Vendor < minimumGain && net > entry.Vendor)
            .OrderByDescending(entry => entry.Net).ToArray();
        var npcBetter = estimates.Where(entry => entry.Net is { } net && entry.Vendor >= net).ToArray();
        var unpriced = estimates.Where(entry => entry.Net is null).ToArray();

        var world = WorldName(character.HomeWorldId);
        var lines = new List<string>
        {
            Loc.F("Inventaire au tableau des ventes · {0} · prix Universalis, {1}.", world, TaxText),
            Loc.F("Seuil « rentable » : au moins {0} de plus qu’à la revente au PNJ et {1} vente(s) par jour.", Gil.Format(minimumGain), Gil.Rate(MinimumVelocity)),
            Loc.F("À mettre en vente ({0}) · total estimé {1}", good.Length, Gil.Format(good.Sum(entry => entry.Net ?? 0))),
        };
        lines.AddRange(good.Take(MaxListedSales).Select(Describe));
        if (good.Length > MaxListedSales)
            lines.Add(Loc.F("  … {0} autres objets rentables.", good.Length - MaxListedSales));
        if (slow.Length > 0)
        {
            lines.Add(Loc.F("Rentables mais lents à partir ({0}) · moins de {1} vente par jour sur {2}", slow.Length, Gil.Rate(MinimumVelocity), world));
            lines.AddRange(slow.Take(10).Select(Describe));
        }
        if (small.Length > 0)
            lines.Add(Loc.F("Sous le seuil ({0}) · total {1} : ", small.Length, Gil.Format(small.Sum(entry => entry.Net ?? 0))) +
                Shortlist(small, entry => $"{Name(entry.Holding)} ×{entry.Holding.Quantity} ≈ {Gil.Format(entry.Net!.Value)}"));
        if (npcBetter.Length > 0)
            lines.Add(Loc.F("Plus rentables chez un PNJ ({0}) : ", npcBetter.Length) +
                Shortlist(npcBetter.OrderByDescending(entry => entry.Vendor).ToArray(), entry => $"{Name(entry.Holding)} ({Gil.Format(entry.Vendor)})"));
        if (doubtful.Length > 0)
            lines.Add(Loc.F("Prix douteux, aucune vente récente ({0}) : ", doubtful.Length) +
                Shortlist(doubtful, entry => Loc.F("{0} (annonce à {1})", Name(entry.Holding), Gil.Format(entry.Price!.WorldListing ?? 0))));
        if (unpriced.Length > 0)
            lines.Add(Loc.F("Sans prix connu sur {0} : {1} objet(s).", world, unpriced.Length));

        var crafts = Try(() => new CraftPlanner(data, character, market!, Tax.Rate).Best(holdings, 5));
        if (crafts is { Length: > 0 })
        {
            lines.Add(Loc.T("Transformations qui rapportent plus que la vente brute (détail : transfo NOM)"));
            lines.AddRange(crafts.Select(plan =>
                Loc.F("  - {0} [#{1}] · bénéfice ≈ {2} · {3}", plan.Result.Name.ExtractText(), plan.Result.RowId, Gil.Format(plan.Profit!.Value), plan.Complexity)));
        }
        if (gearSkipped > 0)
            lines.Add(Loc.F("Équipement non proposé ici ({0} pièce(s)) : sets, meilleure pièce par classe et objets de collection sont gérés par `nettoyage`.", gearSkipped));
        lines.Add(Loc.T("Servants : seuls ceux dont l’inventaire a été ouvert pendant la session sont comptés."));
        return new GuideReply(true, lines);
    }

    internal GuideReply Transform(string query)
    {
        if (Unavailable() is { } error)
            return error;

        Holding[] seeds;
        if (string.IsNullOrWhiteSpace(query))
            seeds = OwnedStacks(byQuality: false);
        else if (FindItem(query, out var problem) is { } item)
            seeds = [new Holding(item.RowId, false, Math.Max(1, character.InventoryCount(item.RowId)), [], item)];
        else
            return problem!;

        var planner = new CraftPlanner(data, character, market!, Tax.Rate);
        var plans = Try(() => string.IsNullOrWhiteSpace(query)
            ? planner.Best(seeds, 15)
            : planner.Plans(seeds).OrderBy(plan => plan.Rank).ThenByDescending(plan => plan.Profit ?? double.MinValue).Take(12).ToArray());
        var prices = FetchPrices(seeds.Where(seed => IsTradable(seed.Row)).Select(seed => seed.ItemId));
        if (plans is null || prices is null)
            return MarketDown();

        var world = WorldName(character.HomeWorldId);
        var lines = new List<string>
        {
            string.IsNullOrWhiteSpace(query)
                ? Loc.F("Transformations rentables depuis ton inventaire · {0}", world)
                : Loc.F("Transformations de {0} [#{1}] · {2}", seeds[0].Row.Name.ExtractText(), seeds[0].ItemId, world),
            Loc.F("Bénéfice = vente du produit ({0}) − valeur de tes ingrédients au marché − achat des ingrédients manquants.", ShortTaxText),
        };
        if (seeds.Length == 1 && prices.TryGetValue((seeds[0].ItemId, false), out var own) && own.SellPrice is { } raw)
            lines.Add(Loc.F("Vente brute : {0} l’unité · {1} vente(s)/jour.", Gil.Format(raw), Gil.Rate(own.WorldVelocity)));
        if (plans.Length == 0)
        {
            lines.Add(string.IsNullOrWhiteSpace(query)
                ? Loc.T("Aucune transformation plus rentable que la vente brute avec les prix actuels.")
                : Loc.T("Aucune recette n’utilise cet objet, ou aucun produit n’a de prix connu."));
            return new GuideReply(true, lines);
        }
        foreach (var plan in plans)
        {
            var profit = plan.Profit is { } value ? Loc.F("bénéfice ≈ {0}", Gil.Format(value)) : Loc.T("bénéfice inconnu");
            lines.Add(Loc.F("- {0} [#{1}] · {2} · {3}", plan.Result.Name.ExtractText(), plan.Result.RowId, profit, plan.Complexity));
            lines.AddRange(plan.Details.Select(detail => $"    {detail}"));
        }
        return new GuideReply(true, lines);
    }

    private GuideReply? Unavailable() =>
        market is null ? GuideReply.Error(Loc.T("Les prix du marché sont indisponibles dans cette session."))
        : character.HomeWorldId == 0 ? GuideReply.Error(Loc.T("Monde d’origine inconnu. Connecte ton personnage puis relance la commande."))
        : null;

    private static GuideReply MarketDown() => GuideReply.Error(Loc.T("Universalis est injoignable pour le moment. Réessaie dans un instant."));

    /// <summary>Runs a market-dependent computation; returns null when Universalis cannot be reached.</summary>
    private static T? Try<T>(Func<T> compute) where T : class
    {
        try
        {
            return compute();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice>? FetchPrices(IEnumerable<uint> ids) =>
        Try(() => market!.Prices(ids.Distinct().ToArray(), character.HomeWorldId));

    /// <summary>The player's stacks merged per item (and per quality when <paramref name="byQuality"/> is set).</summary>
    private Holding[] OwnedStacks(bool byQuality)
    {
        var items = data.Sheet<Item>();
        return character.Stacks.Where(stack => stack.ItemId > 0 && stack.Quantity > 0)
            .GroupBy(stack => (stack.ItemId, Hq: byQuality && stack.Hq))
            .Select(group => items.GetRowOrDefault(group.Key.ItemId) is { } row
                ? new Holding(group.Key.ItemId, group.Key.Hq, group.Sum(stack => stack.Quantity),
                    group.Select(stack => stack.Place).Distinct().ToArray(), row)
                : null)
            .OfType<Holding>().ToArray();
    }

    private static Estimate EstimateOf(Holding holding, IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices, double taxRate)
    {
        prices.TryGetValue((holding.ItemId, holding.Hq), out var price);
        var net = price?.SellPrice * holding.Quantity * (1 - taxRate);
        // NPCs pay about 10 % more for a high-quality item.
        var vendor = (double)holding.Row.PriceLow * holding.Quantity * (holding.Hq ? 1.1 : 1);
        return new Estimate(holding, price, net, vendor);
    }

    private Item? FindItem(string query, out GuideReply? problem)
    {
        problem = null;
        var sheet = data.Sheet<Item>();
        var matches = uint.TryParse(query.Trim().TrimStart('#'), out var id)
            ? sheet.Where(item => item.RowId == id && id > 0).ToArray()
            : Guide.Matches(sheet.Where(item => item.RowId > 0), item => item.Name.ExtractText(), query).Take(12).ToArray();
        if (matches.Length == 1)
            return matches[0];
        problem = matches.Length == 0
            ? GuideReply.Error(Loc.F("Aucun objet trouvé pour « {0} ».", query))
            : GuideReply.Error([Loc.T("Plusieurs objets correspondent. Choisis un ID :"), .. matches.Select(item => $"  - {item.Name.ExtractText()} [#{item.RowId}]")]);
        return null;
    }

    private static string Name(Holding holding) => $"{holding.Row.Name.ExtractText()}{(holding.Hq ? " HQ" : "")}";

    private static string Shortlist(Estimate[] entries, Func<Estimate, string> format) =>
        string.Join(", ", entries.Take(8).Select(format)) + (entries.Length > 8 ? ", …" : ".");

    private static string Describe(Estimate entry)
    {
        var price = entry.Price!;
        var age = price.Updated is { } updated ? Age(DateTimeOffset.UtcNow - updated) : Loc.T("date inconnue");
        var listing = price.WorldListing is { } low ? Loc.F("plus bas {0}", Gil.Format(low)) : Loc.T("aucune annonce");
        var average = price.WorldAverage is { } mean ? Loc.F("moyenne {0}", Gil.Format(mean)) : Loc.T("moyenne inconnue");
        return Loc.F("  - {0} [#{1}] ×{2} · ≈ {3} net · {4} · {5}", Name(entry.Holding), entry.Holding.ItemId, entry.Holding.Quantity, Gil.Format(entry.Net!.Value), listing, average) +
            Loc.F(" · {0} vente(s)/jour · PNJ {1} · relevé {2} · {3}", Gil.Rate(price.WorldVelocity), Gil.Format(entry.Vendor), age, string.Join(", ", entry.Holding.Places));
    }

    private static string Age(TimeSpan span) =>
        span.TotalMinutes < 90 ? Loc.F("il y a {0} min", Math.Max(1, (int)span.TotalMinutes))
        : span.TotalHours < 48 ? Loc.F("il y a {0} h", (int)span.TotalHours)
        : Loc.F("il y a {0} j", (int)span.TotalDays);

    private string WorldName(uint id) =>
        data.Sheet<World>().GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } name ? name : Loc.F("monde #{0}", id);
}
