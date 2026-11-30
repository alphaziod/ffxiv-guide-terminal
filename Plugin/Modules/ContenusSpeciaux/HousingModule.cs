// `logement`: free plots and lottery phase on the character's current world.
//
// Source: PaissaDB (https://paissadb.zhu.codes), a community database fed by players' placard
// readings. Its data can be incomplete or a few hours old: every answer gives the reading age.
// Only the world id is sent; nothing about the character.

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class HousingModule : IGuideModule
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly Dictionary<uint, (DateTimeOffset Time, string Body)> Cache = [];
    private static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(10);

    /// <summary>Downloads the PaissaDB answer for a world (replaced in tests). Null on failure.</summary>
    internal static Func<uint, string?> Fetch = worldId =>
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://paissadb.zhu.codes/worlds/{worldId}");
            request.Headers.UserAgent.ParseAdd("GuideFFXIVTerminal");
            using var response = Http.Send(request);
            return response.IsSuccessStatusCode ? new StreamReader(response.Content.ReadAsStream()).ReadToEnd() : null;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    };

    public IReadOnlyCollection<string> Modes => ["logement"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var worldId = context.Character.CurrentWorldId != 0 ? context.Character.CurrentWorldId : context.Character.HomeWorldId;
        var world = data.Sheet<World>().GetRowOrDefault(worldId)?.Name.ExtractText();
        if (worldId == 0 || world is null)
            return GuideReply.Error(Loc.T("Logement : monde actuel non lu. Connecte ton personnage puis réessaie."));

        string? body;
        DateTimeOffset fetched;
        lock (Cache)
        {
            if (Cache.TryGetValue(worldId, out var cached) && context.Now - cached.Time < CacheLife)
                (fetched, body) = cached;
            else
            {
                body = Fetch(worldId);
                fetched = context.Now;
                if (body is not null)
                    Cache[worldId] = (fetched, body);
            }
        }
        if (body is null)
            return GuideReply.Error(Loc.F("Logement sur {0} : PaissaDB ne répond pas pour l’instant. Réessaie dans quelques minutes.", world));

        List<Plot> plots;
        try
        {
            plots = Parse(body);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return GuideReply.Error(Loc.T("Logement : la réponse de PaissaDB a un format inattendu."));
        }

        var filter = QuestGraph.Normalize(request.Query);
        string SizeFr(int size) => size switch { 0 => "petite", 1 => "moyenne", 2 => "grande", _ => "?" };
        string Size(int size) => size switch { 0 => Loc.T("petite"), 1 => Loc.T("moyenne"), 2 => Loc.T("grande"), _ => "?" };
        string District(uint id) => data.Zone(id) ?? Loc.F("quartier n° {0}", id);
        var shown = plots.Where(plot => filter.Length == 0 || QuestGraph.Normalize(District(plot.District)).Contains(filter)
                || QuestGraph.Normalize(Size(plot.Size)).Contains(filter) || QuestGraph.Normalize(SizeFr(plot.Size)).Contains(filter)).ToArray();

        var lines = new List<string>
        {
            Loc.F("Logement sur {0} — {1} parcelle(s) libre(s) connue(s) · source PaissaDB (relevés de joueurs), téléchargé {2:0} min plus tôt.",
                world, shown.Length, (context.Now - fetched).TotalMinutes),
        };
        var dated = shown.Where(plot => plot.PhaseUntil is not null).ToArray();
        var phases = dated.Where(plot => plot.PhaseUntil > context.Now).GroupBy(plot => (plot.Phase, plot.PhaseUntil)).OrderBy(group => group.Key.PhaseUntil).FirstOrDefault();
        if (phases is null && dated.Length > 0)
            lines.Add(Loc.F("Loterie : état de phase périmé ou inconnu (dernière fin annoncée : {0}) · source PaissaDB",
                context.Local(dated.Max(plot => plot.PhaseUntil)!.Value)));
        else if (phases is not null)
            lines.Add(Loc.F("Loterie : {0} jusqu’au {1} · source PaissaDB",
                phases.Key.Phase switch { 1 => Loc.T("inscriptions ouvertes"), 2 => Loc.T("résultats"), 3 => Loc.T("indisponible"), _ => Loc.T("phase inconnue") },
                context.Local(phases.Key.PhaseUntil!.Value)));
        foreach (var district in shown.GroupBy(plot => plot.District).OrderBy(group => District(group.Key)))
        {
            lines.Add(Loc.F("{0} : {1} libre(s)", District(district.Key), district.Count()));
            foreach (var plot in district.OrderByDescending(plot => plot.Size).ThenBy(plot => plot.Price).Take(6))
                lines.Add(Loc.F("  - secteur {0}, parcelle {1} · {2} · {3} · {4}{5} · vu il y a {6}",
                    plot.Ward, plot.Number, Size(plot.Size), Gil.Format(plot.Price), Buyers(plot.PurchaseSystem, true),
                    plot.Entries is { } entries ? Loc.F(" · {0} inscription(s)", entries) : "",
                    ResetClock.Duration(context.Now - plot.Updated)));
            if (district.Count() > 6)
                lines.Add(Loc.F("  … et {0} autre(s) : `logement {1}`.", district.Count() - 6, District(district.Key)));
        }
        lines.Add(Loc.T("Conditions d’achat (règles du jeu, non lues sur ton personnage) : maison individuelle → niveau 50 et grade de sous-lieutenant dans une Grande Compagnie ; maison de compagnie libre → droits d’achat dans la compagnie."));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                monde = world,
                source = "PaissaDB",
                parcelles = shown.Select(plot => new
                {
                    quartier = District(plot.District), secteur = plot.Ward, parcelle = plot.Number, taille = SizeFr(plot.Size),
                    prix = plot.Price, achat = Buyers(plot.PurchaseSystem), inscriptions = plot.Entries, vu = plot.Updated,
                }).ToArray(),
            },
        };
    }

    /// <summary>PaissaDB purchase flags: 1 = lottery, 2 = free companies only, 4 = individuals only.</summary>
    private static string Buyers(int flags, bool translate = false)
    {
        string Word(string french) => translate ? Loc.T(french) : french;
        return ((flags & 1) != 0 ? Word("loterie") : Word("premier arrivé"))
            + ((flags & 2) != 0 ? ", " + Word("compagnies libres") : (flags & 4) != 0 ? ", " + Word("particuliers") : "");
    }

    internal sealed record Plot(uint District, int Ward, int Number, int Size, long Price, int PurchaseSystem, int? Entries,
        int? Phase, DateTimeOffset? PhaseUntil, DateTimeOffset Updated);

    internal static List<Plot> Parse(string body)
    {
        using var document = JsonDocument.Parse(body);
        var plots = new List<Plot>();
        foreach (var district in document.RootElement.GetProperty("districts").EnumerateArray())
            foreach (var plot in district.GetProperty("open_plots").EnumerateArray())
            {
                int? Int(string name) => plot.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
                DateTimeOffset? Time(string name) => plot.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)(value.GetDouble() * 1000)) : null;
                // PaissaDB numbers wards and plots from 0; the game shows them from 1.
                plots.Add(new Plot(district.GetProperty("id").GetUInt32(), (Int("ward_number") ?? -1) + 1, (Int("plot_number") ?? -1) + 1, Int("size") ?? -1,
                    plot.GetProperty("price").GetInt64(), Int("purchase_system") ?? 0, Int("lotto_entries"), Int("lotto_phase"),
                    Time("lotto_phase_until"), Time("last_updated_time") ?? DateTimeOffset.UnixEpoch));
            }
        return plots;
    }
}
