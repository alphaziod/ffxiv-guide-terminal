// `eureka`, `bozja`, `croissant`, `ile`, `cosmique`: field operations and other special content.
//
// The game only exposes the progress of these contents (elemental level, knowledge level,
// island rank…) while the character is inside them. So every time a command runs inside one of
// these zones, the values are saved locally with their date; outside, the guide shows the saved
// values ("en cache") and the unlock state of the zones (read from the duty unlock flags).

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Values read inside a special zone, already worded (label → value), with the reading time.</summary>
internal sealed record SpecialReading
{
    public string Content { get; init; } = "";
    public DateTimeOffset Time { get; init; }
    public List<string[]> Values { get; init; } = [];
}

/// <summary>What the reader copies from the game.</summary>
/// <param name="TerritoryUse">TerritoryIntendedUse of the current zone.</param>
/// <param name="Live">Values of the special content the character is in right now, or null.</param>
/// <param name="Festivals">Active seasonal events (Festival row, phase).</param>
internal sealed record SpecialSnapshot(uint TerritoryUse, SpecialReading? Live, IReadOnlyList<(ushort Id, ushort Phase)> Festivals);

internal sealed partial class SpecialContentModule : IGuideModule
{
    /// <summary>One special content: command, title, how to recognise its zones and duties in the sheets.</summary>
    internal sealed record Kind(string Mode, string Title, uint[] TerritoryUses, uint[] ContentTypes, string HowToRead, string[] SeeAlso);

    /// <summary>
    /// Game constants (TerritoryIntendedUse and ContentType rows), the same for every character:
    /// 41 = Eureka zones, 48 = Bozja zones, 61 = Occult Crescent, 49 = Island Sanctuary, 60 = Cosmic Exploration.
    /// </summary>
    internal static readonly Kind[] Kinds =
    [
        new("eureka", "Eurêka", [41], [26], "entre dans une zone d’Eurêka une fois", ["`reliques` (armes d’Eurêka)", "`monnaies`"]),
        new("bozja", "Bozja et Zadnor", [48], [29], "entre au Front sud de Bozja ou à Zadnor une fois", ["`reliques` (armes de la Résistance)", "`monnaies`"]),
        new("croissant", "Croissant occulté (Île de Lunule)", [61], [38], "entre sur l’Île de Lunule une fois", ["`monnaies`"]),
        new("ile", "Île de félicité", [49], [], "va sur ton île une fois", ["`monnaies`"]),
        new("cosmique", "Exploration cosmique", [60], [], "va sur un chantier d’exploration cosmique une fois", ["`monnaies`"]),
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Saved readings when the plugin folder is unknown (tests).</summary>
    private static readonly Dictionary<string, Dictionary<string, SpecialReading>> Memory = [];

    public IReadOnlyCollection<string> Modes => Kinds.Select(kind => kind.Mode).ToArray();

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var kind = Kinds.First(entry => entry.Mode == request.Mode);
        var snapshot = context.SnapshotAs<SpecialSnapshot>();
        var saved = Load(context);
        if (snapshot?.Live is { } live && Kinds.FirstOrDefault(entry => entry.TerritoryUses.Contains(snapshot.TerritoryUse)) is { } here)
        {
            saved[here.Mode] = live with { Content = here.Mode };
            Save(context, saved);
        }

        var lines = new List<string> { Loc.F("{0} :", Loc.T(kind.Title)) };
        var data = context.Data;

        // Zones and duties: unlocked or not, from the game's unlock flags.
        var duties = kind.ContentTypes.Length == 0 ? [] : data.Sheet<ContentFinderCondition>()
            .Where(duty => !duty.Name.IsEmpty && kind.ContentTypes.Contains(duty.ContentType.RowId)).ToArray();
        var dutyStates = duties.Select(duty => (Duty: duty, Unlocked: SafeUnlocked(context.Character, duty))).ToArray();
        if (dutyStates.Length > 0)
        {
            var open = dutyStates.Count(state => state.Unlocked == true);
            lines.Add(Loc.F("Zones et missions : {0}/{1} débloquées · détecté", open, dutyStates.Length));
            foreach (var (duty, unlocked) in dutyStates)
                lines.Add(Loc.F("  [{0}] {1}", unlocked switch { true => Loc.T("débloqué"), false => Loc.T("pas encore disponible"), null => Loc.T("non lu") }, duty.Name.ExtractText()));
        }

        // Progress values: live when inside, saved otherwise.
        var inside = snapshot is not null && kind.TerritoryUses.Contains(snapshot.TerritoryUse);
        if (inside && snapshot!.Live is { } now)
        {
            lines.Add(Loc.T("Progression (lue maintenant, tu es dans la zone) · détecté"));
            lines.AddRange(now.Values.Select(value => Loc.F("  {0} : {1}", Loc.T(value[0]), value[1])));
        }
        else if (saved.TryGetValue(kind.Mode, out var cached))
        {
            lines.Add(Loc.F("Progression en cache (relevé le {0}, il y a {1}) :", context.Local(cached.Time), ResetClock.Duration(context.Now - cached.Time)));
            lines.AddRange(cached.Values.Select(value => Loc.F("  {0} : {1}", Loc.T(value[0]), value[1])));
        }
        else
            lines.Add(Loc.F("Progression : non lu. Le jeu ne la donne que dans la zone : {0}, puis relance `{1}`.", Loc.T(kind.HowToRead), kind.Mode));

        lines.Add(Loc.F("Voir aussi : {0}.", string.Join(", ", kind.SeeAlso.Select(Loc.T))));
        var reading = inside ? snapshot!.Live : saved.GetValueOrDefault(kind.Mode);
        return new GuideReply(true, lines)
        {
            Data = new
            {
                contenu = kind.Mode,
                zones = dutyStates.Select(state => new { id = state.Duty.RowId, nom = state.Duty.Name.ExtractText(), debloque = state.Unlocked }).ToArray(),
                progression = reading is null ? null : new
                {
                    source = inside ? "détecté" : "en cache",
                    releve = reading.Time,
                    valeurs = reading.Values.ToDictionary(value => value[0], value => value[1]),
                },
            },
        };
    }

    private static bool? SafeUnlocked(ICharacter character, ContentFinderCondition duty)
    {
        try
        {
            return character.DutyUnlocked(duty);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string? FileOf(ModuleContext context) => context.StorageDirectory is null ? null
        : Path.Combine(context.StorageDirectory, "contenus-speciaux", (context.Character.CharacterKey is { Length: > 0 } key ? key : "inconnu") + ".json");

    private static Dictionary<string, SpecialReading> Load(ModuleContext context)
    {
        if (FileOf(context) is not { } file)
        {
            lock (Memory)
                return new(Memory.GetValueOrDefault(context.Character.CharacterKey) ?? []);
        }
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, SpecialReading>>(File.ReadAllText(file), Json) ?? [] : [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Save(ModuleContext context, Dictionary<string, SpecialReading> saved)
    {
        if (FileOf(context) is not { } file)
        {
            lock (Memory)
                Memory[context.Character.CharacterKey] = new(saved);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(saved, Json));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The answer is still right; only the cache is missing next time.
        }
    }
}
