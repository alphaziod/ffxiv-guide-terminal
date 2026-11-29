// `ventes`: what the retainers have on the market board, compared with the cheapest listing on the
// home world. Listings are only readable while a retainer's sale list is open: same cache as `inventaire`.

namespace GuideFFXIVTerminal;

internal sealed partial class VentesModule : IGuideModule
{
    private const int MaxLines = 25;

    public IReadOnlyCollection<string> Modes => ["ventes"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var snapshot = context.SnapshotAs<InventorySnapshot>();
        var retainers = RetainerStore.Merge(context.StorageDirectory, context.Character.CharacterKey, snapshot, context.Now);
        if (retainers.Count == 0)
            return GuideReply.Error(Loc.T("Servants non lus : parle à une sonnette d’appel une fois pour que le jeu charge la liste, puis ouvre la liste de vente de chaque servant."));

        var known = retainers.Where(retainer => retainer.Listings is not null).ToArray();
        var unread = retainers.Where(retainer => retainer.Listings is null).Select(retainer => retainer.Name).ToArray();
        var rows = known.SelectMany(retainer => retainer.Listings!.Select(listing => (Retainer: retainer, Listing: listing))).ToArray();

        IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice>? prices = null;
        string? marketNote = null;
        if (rows.Length > 0)
        {
            if (context.Market is null || context.Character.HomeWorldId == 0)
                marketNote = Loc.T("prix du marché indisponibles (monde d’origine inconnu ou service hors ligne)");
            else
                try
                {
                    prices = context.Market.Prices(rows.Select(row => row.Listing.ItemId).Distinct().ToArray(), context.Character.HomeWorldId);
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
                {
                    marketNote = Loc.T("Universalis ne répond pas, réessaie dans quelques minutes");
                }
        }

        var lines = new List<string>();
        var data2 = new List<object>();
        var above = 0;
        foreach (var (retainer, listing) in rows)
        {
            MarketPrice? market = prices is not null && prices.TryGetValue((listing.ItemId, listing.Hq), out var found) ? found : null;
            // Universalis' listing already contains ours when it is the cheapest: "above" only counts a strictly lower listing.
            var cheapest = market?.WorldListing;
            var verdict = prices is null ? Loc.T("prix marché non lu")
                : cheapest is null ? Loc.T("aucune annonce sur le marché du monde")
                : listing.Price > cheapest.Value ? Loc.F("au-dessus du moins cher ({0}, +{1} soit +{2} %)", Gil.Number(cheapest.Value), Gil.Number(listing.Price - cheapest.Value), Gil.Rate((listing.Price - cheapest.Value) * 100d / cheapest.Value))
                : listing.Price == (uint)cheapest.Value ? Loc.T("au prix le plus bas du marché") : Loc.F("moins cher que le marché ({0})", Gil.Number(cheapest.Value));
            if (cheapest is { } low && listing.Price > low)
                above++;
            var source = RetainerStore.Provenance(retainer.ListingsLive, retainer.ListingsReadAt, context.Now);
            lines.Add(Loc.F("  {0}{1} ×{2} à {3} · {4} · servant {5} · {6}", SystemeText.ItemName(data, listing.ItemId), listing.Hq ? " HQ" : "", listing.Quantity, Gil.Number(listing.Price), verdict, retainer.Name, source));
            data2.Add(new
            {
                servant = retainer.Name, objet = listing.ItemId, nom = SystemeText.ItemName(data, listing.ItemId), hq = listing.Hq, quantite = listing.Quantity,
                prix = listing.Price, moinsCherMonde = cheapest, auDessus = cheapest is { } c && listing.Price > c, source,
            });
        }

        var total = rows.Sum(row => (long)row.Listing.Price * row.Listing.Quantity);
        var header = rows.Length == 0
            ? Loc.F("Ventes — aucune annonce lue{0}.", known.Length > 0 ? Loc.T(" (les servants lus n’ont rien en vente)") : "")
            : Loc.F("Ventes — {0} annonce(s) chez {1} servant(s), valeur affichée {2}", rows.Length, known.Count(retainer => retainer.Listings!.Count > 0), Gil.Format(total)) +
              (prices is null ? "" : Loc.F(" · {0} au-dessus du moins cher du monde", above)) + ".";
        var all = new List<string> { header };
        all.AddRange(lines.Take(MaxLines));
        if (lines.Count > MaxLines)
            all.Add("  " + SystemeText.More(lines.Count - MaxLines, Loc.T("`inventaire NOM` pour un objet précis")));
        if (marketNote is not null)
            all.Add(Loc.F("Comparaison au marché : {0}.", marketNote));
        else if (prices is not null)
            all.Add(Loc.F("Prix de comparaison : moins cher du monde d’origine, Universalis (relevé {0}).", prices.Values.Select(price => price.Updated).Where(at => at is not null).Min() is { } oldest ? SystemeText.Age(oldest, context.Now) : Loc.T("à date inconnue")));
        if (unread.Length > 0)
            all.AddRange(unread.Select(name => Loc.F("Servant {0} : {1} (ses annonces ne sont pas comptées).", name, RetainerStore.OpenListingsHint)));
        return new GuideReply(true, all) { Data = new { annonces = data2, valeurAffichee = total, auDessus = above, servantsNonLus = unread } };
    }
}
