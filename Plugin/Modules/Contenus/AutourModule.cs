// `autour [ZONE|ici]`: completion balance of one zone, in separate categories (never one mixed percentage).
//
// Each category states where its numbers come from: détecté (read in game memory), calculé (game data and
// community tables) or non lu. What the game never exposes (fate progress, real hunt mark positions) is
// listed in `nonSuivi` instead of being invented.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Vistas already seen (null = not read).</summary>
internal sealed record AutourSnapshot(IReadOnlySet<uint>? VistasDone);

internal sealed record AutourQuests(int Total, int Terminees, int Accessibles, int BleuesRestantes, int EnCours, int Bloquees, int AConfirmer, string Ensemble);
internal sealed record AutourCurrents(int Total, int Obtenus, bool VolDebloque, string Ensemble);
internal sealed record AutourVistas(int Total, int? Vus);
internal sealed record AutourFates(int Total, string[] Noms, int? Progression);
internal sealed record AutourMarks(int B, int A, int S);
internal sealed record AutourMerchant(string Pnj, double? X, double? Y, string? Etherite, string[] Boutiques);
internal sealed record AutourContent(uint Id, string Nom, bool? Debloque, string Lien, QuestPlace? Quete);

internal sealed record AutourCategories(AutourQuests Quetes, AutourCurrents? Vents, AutourVistas Panoramas, AutourFates Alea, AutourMarks Marques,
    AutourMerchant[] Marchands, int MarchandsTotal, AutourContent[] Contenus);

internal sealed record AutourCard(string Zone, uint Territoire, string? Extension, string? Region, AutourCategories Categories,
    Dictionary<string, string> Provenances, string[] NonSuivi);

internal sealed partial class AutourModule : IGuideModule
{
    private const int MaxJsonMerchants = 60;
    private const int MaxTextMerchants = 10;
    private const int MaxTextContents = 12;

    public IReadOnlyCollection<string> Modes => ["autour"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests | ModuleNeeds.Teleports | ModuleNeeds.Flight;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var query = QuestGraph.Normalize(request.Query);
        uint[] territories;
        if (query is "" or "ici")
        {
            var here = context.Character.TerritoryId;
            if (here == 0 || data.Zone(here) is not { Length: > 0 })
                return GuideReply.Error("La zone actuelle est inconnue. Indique un nom de zone : `autour Forêt centrale`.");
            territories = [here];
        }
        else
        {
            var zones = data.Zones.TerritoryIds.Select(id => (Id: id, Name: data.Zone(id) ?? "")).Where(zone => zone.Name.Length > 0).Distinct().ToArray();
            var choices = Guide.Matches(zones, zone => zone.Name, request.Query).ToArray();
            if (choices.Length == 0)
                return GuideReply.Error($"Zone introuvable pour « {request.Query} ».");
            var names = choices.Select(zone => zone.Name).Distinct().ToArray();
            if (names.Length > 1)
                return GuideReply.Error(["Précise le nom de la zone :", .. names.Take(12).Select(name => $"  - {name}")]);
            territories = choices.Select(zone => zone.Id).ToArray();
        }

        var card = Build(context, territories);
        return new GuideReply(true, Text(card)) { Data = card };
    }

    private AutourCard Build(ModuleContext context, uint[] territories)
    {
        var data = context.Data;
        var character = context.Character;
        var primary = territories[0];
        var zoneName = data.Zone(primary) ?? $"Zone #{primary}";
        var row = data.Sheet<TerritoryType>().GetRowOrDefault(primary);
        var extension = data.Sheet<ExVersion>().GetRowOrDefault(row?.ExVersion.RowId ?? 0)?.Name.ExtractText();
        var region = data.Place(row?.PlaceNameRegion.RowId ?? 0);
        var provenances = new Dictionary<string, string>();
        var unread = new List<string>();

        // Quests: unique, non-festival quests that start in the zone and can still reach this character (same set as `zone`).
        var quests = Quests(context, territories);
        provenances["quetes"] = "détecté (terminées, en cours) · calculé (accessibles, bloquées)";

        // Aether currents: the flight progression of the zone, as `vol` counts it.
        var region_ = data.Flights.Regions.FirstOrDefault(entry => territories.Any(entry.TerritoryIds.Contains));
        AutourCurrents? currents = null;
        if (region_ is not null)
        {
            var unlocked = character.FlyingZones.Contains(region_.Set.RowId);
            currents = new AutourCurrents(region_.Currents.Length,
                unlocked ? region_.Currents.Length : region_.Currents.Count(current => character.AttunedCurrents.Contains(current.Row.RowId)), unlocked,
                "vents du terrain + quêtes de vol de la progression de cette zone (comme `vol`)");
            provenances["vents"] = "détecté";
        }
        else
            provenances["vents"] = "sans objet : aucune progression de vol répertoriée pour cette zone";

        var vistas = VistaCatalog.For(data).All.Where(vista => territories.Contains(vista.Territory)).ToArray();
        var done = context.SnapshotAs<AutourSnapshot>()?.VistasDone;
        var panoramas = new AutourVistas(vistas.Length, done is null ? null : vistas.Count(vista => done.Contains(vista.Id)));
        provenances["panoramas"] = done is null ? "non lu : état du carnet d’exploration non obtenu" : "détecté";
        if (done is null)
            unread.Add("panoramas vus (état du carnet d’exploration non lu)");

        var index = AutourIndex.For(data);
        var fates = territories.SelectMany(index.Fates).DistinctBy(fate => fate.RowId).ToArray();
        var alea = new AutourFates(fates.Length, [.. fates.Select(fate => fate.Name.ExtractText()).Distinct().Order(StringComparer.Ordinal)], null);
        provenances["alea"] = "calculé : ALÉA des zones ouvertes rattachés par leur plan de zone ; progression non lue";
        unread.Add("progression des ALÉA (le jeu ne l’expose pas)");

        var marks = new AutourMarks(territories.Sum(id => HuntSpawns.For(id, 'B').Count()), territories.Sum(id => HuntSpawns.For(id, 'A').Count()),
            territories.Sum(id => HuntSpawns.For(id, 'S').Count()));
        provenances["marques"] = "calculé : nombre de points d’apparition où un repaire de ce rang peut apparaître (relevés communautaires HuntHelper) ; un même point peut servir à plusieurs rangs, ce n’est pas un nombre de marques";
        unread.Add("position réelle des marques de chasse");

        var shops = territories.SelectMany(index.Shops).OrderBy(shop => shop.Name, StringComparer.Create(CollectionsText.French, false)).ToArray();
        var merchants = shops.Take(MaxJsonMerchants).Select(shop =>
        {
            var (x, y) = StructuredPoints.At(data, shop.Spot);
            return new AutourMerchant(shop.Name, x, y, Locate.NearestAetheryte(data, shop.Spot), shop.Shops);
        }).ToArray();
        provenances["marchands"] = "calculé : PNJ avec une boutique de gils ou d’échange que les données du jeu placent dans la zone (ligne de niveau) ; les PNJ sans position dans ces données manquent";
        unread.Add("marchands sans position dans les données du jeu");

        var contents = territories.SelectMany(index.Contents).DistinctBy(entry => entry.Duty.RowId)
            .OrderBy(entry => entry.Duty.ClassJobLevelRequired).ThenBy(entry => entry.Duty.Name.ExtractText(), StringComparer.Ordinal)
            .Select(entry => new AutourContent(entry.Duty.RowId, entry.Duty.Name.ExtractText(), character.DutyUnlocked(entry.Duty), entry.Link, entry.Quest)).ToArray();
        provenances["contenus"] = "calculé : seuls les liens quête de déblocage → mission présents dans les données sont retrouvés ; l’entrée physique d’un donjon n’est pas rattachée à une zone";
        unread.Add("entrées de donjons, épreuves et raids sans quête de déblocage répertoriée");

        return new AutourCard(zoneName, primary, string.IsNullOrWhiteSpace(extension) ? null : extension, string.IsNullOrWhiteSpace(region) ? null : region,
            new AutourCategories(quests, currents, panoramas, alea, marks, merchants, shops.Length, contents), provenances, [.. unread]);
    }

    private static AutourQuests Quests(ModuleContext context, uint[] territories)
    {
        var data = context.Data;
        var character = context.Character;
        var availability = new QuestAvailability(data, character);
        int done = 0, active = 0, accessible = 0, blocked = 0, unconfirmed = 0, blueRemaining = 0;
        foreach (var located in territories.SelectMany(data.Zones.Quests))
        {
            var quest = located.Quest;
            if (located.Quest.Festival.RowId > 0 || quest.IsRepeatable || quest.DailyQuestPool != 0)
                continue;
            var completed = character.Completed(quest.RowId);
            var sequence = character.Sequence(quest.RowId);
            var access = completed || sequence.HasValue ? null : availability.Check(quest);
            if (access is { Excluded: true })
                continue;
            if (completed)
                done++;
            else
            {
                if (sequence.HasValue)
                    active++;
                else if (access is { Blockers.Length: 0, Unknowns.Length: 0 })
                    accessible++;
                else if (access is { Blockers.Length: > 0 })
                    blocked++;
                else if (access is { Unknowns.Length: > 0 })
                    unconfirmed++;
                if (located.Blue)
                    blueRemaining++;
            }
        }
        return new AutourQuests(done + active + accessible + blocked + unconfirmed, done, accessible, blueRemaining, active, blocked, unconfirmed,
            "quêtes uniques qui commencent dans la zone, hors quotidiennes, répétables, saisonnières et variantes verrouillées par un choix ; les terminées comptent dans le total");
    }

    private static List<string> Text(AutourCard card)
    {
        var categories = card.Categories;
        var lines = new List<string>();
        lines.Add($"Autour de moi — {card.Zone}{(card.Region is null ? "" : $" · {card.Region}")}{(card.Extension is null ? "" : $" ({card.Extension})")}. Catégories séparées, chacune avec sa source.");

        var quests = categories.Quetes;
        lines.Add($"Quêtes : {quests.Terminees}/{quests.Total} terminées ({CollectionsText.Percent(quests.Terminees, quests.Total)}) · {quests.Accessibles} accessibles · {quests.BleuesRestantes} bleues restantes · {quests.EnCours} en cours · {quests.Bloquees} bloquées · {quests.AConfirmer} à confirmer [{card.Provenances["quetes"]}].");
        if (categories.Vents is { } currents)
            lines.Add($"Vents éthérés : {currents.Obtenus}/{currents.Total} obtenus ({CollectionsText.Percent(currents.Obtenus, currents.Total)}) · vol {(currents.VolDebloque ? "débloqué" : "à débloquer")} [{card.Provenances["vents"]}].");
        else
            lines.Add($"Vents éthérés : {card.Provenances["vents"]}.");
        var vistas = categories.Panoramas;
        lines.Add(vistas.Total == 0 ? "Panoramas : aucun dans cette zone [calculé]."
            : vistas.Vus is { } seen ? $"Panoramas : {seen}/{vistas.Total} vus ({CollectionsText.Percent(seen, vistas.Total)}) [détecté]."
            : $"Panoramas : {vistas.Total} dans la zone, état non lu [non lu].");
        var alea = categories.Alea;
        lines.Add($"ALÉA : {alea.Total} dans la zone, progression non lue [calculé]{(alea.Noms.Length > 0 ? $" — ex. {string.Join(", ", alea.Noms.Take(4))}" : "")}.");
        var marks = categories.Marques;
        lines.Add($"Marques de chasse : points d’apparition possibles — B {marks.B} · A {marks.A} · S {marks.S} [calculé, relevés communautaires ; mêmes points partagés entre rangs].");

        lines.Add(categories.MarchandsTotal == 0 ? "Marchands : aucun PNJ avec boutique trouvé dans la zone [calculé]."
            : $"Marchands : {categories.MarchandsTotal} PNJ avec boutique [calculé].");
        foreach (var merchant in categories.Marchands.Take(MaxTextMerchants))
            lines.Add($"  - {merchant.Pnj}{(merchant.X is { } x && merchant.Y is { } y ? FormattableString.Invariant($" (X {x:F1} · Y {y:F1})") : "")}{(merchant.Etherite is null ? "" : $" · éthérite {merchant.Etherite}")} — {string.Join(", ", merchant.Boutiques)}");
        if (categories.MarchandsTotal > MaxTextMerchants)
            lines.Add($"  … et {categories.MarchandsTotal - MaxTextMerchants} autres : `ffxiv-guide autour --json`.");

        if (categories.Contenus.Length == 0)
            lines.Add("Contenus : aucune mission rattachée à cette zone dans les données [calculé].");
        else
        {
            lines.Add($"Contenus : {categories.Contenus.Length} mission(s) rattachée(s) à la zone [calculé].");
            foreach (var content in categories.Contenus.Take(MaxTextContents))
                lines.Add($"  - {content.Nom} [#{content.Id}] · {(content.Debloque switch { true => "débloquée", false => "à débloquer", _ => "déblocage non lu" })} · {content.Lien}");
            if (categories.Contenus.Length > MaxTextContents)
                lines.Add($"  … et {categories.Contenus.Length - MaxTextContents} autres : `--json`.");
        }
        lines.Add($"Non suivi : {string.Join(" ; ", card.NonSuivi)}.");
        return lines;
    }
}
