// Data exchanged between the terminal, the plugin and the guide commands.
//
// ICharacter is the only view the guide has of the player. The plugin implements it from
// game memory (LiveCharacter); the tests implement it with fixed values.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One terminal request. JSON names are the camelCase forms of these properties.</summary>
/// <param name="Mode">Command name: journal, zone, vol, quete, suite, objet, butin, objectif, vente, transfo, chasse, carte.</param>
/// <param name="Couleur">zone filter: "toutes", "bleue" or "rouge".</param>
/// <param name="Etherite">zone filter: aetheryte name.</param>
/// <param name="Mission">butin: duty name used to disambiguate a boss.</param>
/// <param name="Cible">carte: what to mark (quete, objet, vents, chasse, efface).</param>
/// <param name="Minimum">vente: minimum gain over the NPC price, in gil.</param>
/// <param name="Fuseau">IANA time zone of the terminal (Europe/Paris…), used to show reset times.</param>
/// <param name="Objectif">priorites: objective (gils, equipement, pgs…); economie: gil target.</param>
/// <param name="Options">Module commands: "--name value" → ["name"] = "value", "--flag" → ["flag"] = "true".</param>
/// <param name="Langue">Answer language: fr, en, de or ja (fr when missing, as older terminals send nothing).</param>
internal sealed record GuideRequest(int Version, string Mode, string Query, string? Couleur = null, string? Etherite = null,
    string? Mission = null, string? Cible = null, int? Minimum = null, string? Fuseau = null, string? Objectif = null,
    IReadOnlyDictionary<string, string>? Options = null, string? Langue = null);

/// <summary>Answer sent back to the terminal: success flag, French text lines and optional structured data.</summary>
internal sealed record GuideReply(bool Ok, IReadOnlyList<string> Lines)
{
    /// <summary>Structured form of the answer (activity commands), shown by `--json`.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public object? Data { get; init; }

    internal static GuideReply Error(params string[] lines) => new(false, lines);
    internal static GuideReply Output(params string[] lines) => new(true, lines);
}

/// <summary>One inventory slot that could be sold. <see cref="Place"/> is a French label (sacs, arsenal…).</summary>
internal readonly record struct InventoryStack(uint ItemId, int Quantity, bool Hq, string Place);

/// <summary>A mark bill held by the player.</summary>
/// <param name="OrderType">MobHuntOrderType row (also the index in the game's MobHunt arrays).</param>
/// <param name="OrderRow">MobHuntOrder row whose sub-rows are the bill's targets.</param>
/// <param name="Kills">Targets already defeated, one counter per sub-row.</param>
internal sealed record HuntBill(uint OrderType, uint OrderRow, int[] Kills);

/// <summary>What the guide may know about the player. Default members return "unknown".</summary>
internal interface ICharacter
{
    bool IsReady { get; }
    uint TerritoryId { get; }
    uint CurrentJobId { get; }
    int CurrentJobLevel { get; }
    uint? EquippedMainHandId { get; }
    IReadOnlySet<uint> UnlockedAetherytes { get; }
    IReadOnlySet<uint> AttunedCurrents { get; }
    IReadOnlySet<uint> FlyingZones { get; }
    byte? Sequence(uint questId);
    bool Completed(uint questId);
    (int Rank, int Points)? Reputation(uint tribeId);
    int InventoryCount(uint itemId, bool hqOnly = false);
    int JobLevel(ClassJob job);
    bool? DutyUnlocked(ContentFinderCondition duty);
    bool? ItemUnlocked(Item item);
    uint HomeWorldId => 0;
    uint FirstClassId => 0;
    uint StartTownId => 0;
    IReadOnlyList<InventoryStack> Stacks => [];
    IReadOnlyList<HuntBill> HuntBills => [];
    bool? RecipeUnlocked(Recipe recipe) => null;
    bool? SecretBookUnlocked(SecretRecipeBook book) => null;

    /// <summary>Whether a class or job is unlocked on this character, or null when unknown.</summary>
    bool? ClassJobUnlocked(uint classJobId) => null;

    /// <summary>Items currently equipped (main hand first), for relic quests.</summary>
    IReadOnlyCollection<uint> EquippedItems => [];

    /// <summary>True when the currency container (gil, tomestones, seals) was read with the bags.</summary>
    bool CurrencyContainerRead => false;

    /// <summary>Level of every class and job, read once per request (empty when not read).</summary>
    IReadOnlyDictionary<uint, int> JobLevels => new Dictionary<uint, int>();

    /// <summary>Highest expansion owned (0 = A Realm Reborn), or -1 when unknown.</summary>
    int MaxExpansion => -1;

    /// <summary>Grand Company joined (0 = none), or null when unknown.</summary>
    uint? GrandCompanyId => null;

    /// <summary>Rank in a Grand Company (1 = Maelstrom, 2 = Twin Adder, 3 = Immortal Flames), or null when unknown.</summary>
    int? GrandCompanyRank(uint company) => null;

    /// <summary>Recurring activities read from the game, or null when not read for this command.</summary>
    ActivitySnapshot? Activities => null;

    /// <summary>Object read on the game thread by the module of this command (see GuideModule.cs), or null.</summary>
    object? ModuleSnapshot => null;

    /// <summary>Anonymous key of the character (hash of the content id) for local files, or "" when unknown.</summary>
    string CharacterKey => "";

    /// <summary>Displayed character name, read only for an explicit identity request.</summary>
    string CharacterName => "";

    /// <summary>World the character is on right now (differs from the home world while travelling), 0 when unknown.</summary>
    uint CurrentWorldId => 0;

    /// <summary>Language of the game client (French, English, German, Japanese…), or "" when unknown.</summary>
    string ClientLanguage => "";

    /// <summary>Version of the game files (ffxivgame.ver), or "" when unknown.</summary>
    string GameVersion => "";
}
