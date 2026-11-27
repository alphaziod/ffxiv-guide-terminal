// What the game lets the plugin read about recurring activities. Every value is nullable:
// null means "the game did not give it" and the guide then says so instead of guessing.

namespace GuideFFXIVTerminal;

/// <summary>A retainer, as listed by the game once the retainer list is loaded.</summary>
/// <param name="VentureDone">End of the current venture (null when no venture is running).</param>
/// <param name="MarketExpires">End of the market listings (null when nothing is listed).</param>
internal sealed record RetainerState(int Level, uint VentureId, DateTimeOffset? VentureDone, int MarketItems, DateTimeOffset? MarketExpires);

/// <summary>A duty and whether the character has unlocked and completed it.</summary>
internal sealed record DutyState(uint DutyId, bool Unlocked, bool Completed);

internal sealed record ActivitySnapshot
{
    /// <summary>Stable, anonymous key of the character (hash of its content id) for manual marks.</summary>
    internal string CharacterKey { get; init; } = "";

    /// <summary>ContentRoulette row → daily bonus already obtained.</summary>
    internal IReadOnlyDictionary<uint, bool> Roulettes { get; init; } = new Dictionary<uint, bool>();

    /// <summary>Allied society quests that can still be accepted today.</summary>
    internal int? TribeAllowances { get; init; }

    internal int? LeveAllowances { get; init; }
    internal DateTimeOffset? NextLeveAllowances { get; init; }

    /// <summary>Custom deliveries still possible this week (all clients together).</summary>
    internal int? CustomDeliveryAllowances { get; init; }

    internal bool? HasWondrousTails { get; init; }
    internal int? WondrousTailsStickers { get; init; }
    internal int? WondrousTailsSecondChances { get; init; }
    internal DateTimeOffset? WondrousTailsExpires { get; init; }

    /// <summary>When the next treasure map can be deciphered or gathered.</summary>
    internal DateTimeOffset? NextMapAllowance { get; init; }
    internal DateTimeOffset? NextChallengeLogReset { get; init; }

    /// <summary>Null when the game has not loaded the retainer list yet (it does at a summoning bell).</summary>
    internal IReadOnlyList<RetainerState>? Retainers { get; init; }

    /// <summary>Currency item → amount held (gil, seals, tomestones, scrips, MGP…).</summary>
    internal IReadOnlyDictionary<uint, int> Currencies { get; init; } = new Dictionary<uint, int>();
    internal int? WeeklyTomestones { get; init; }
    internal int? WeeklyTomestoneLimit { get; init; }
    internal uint? LimitedTomestoneItem { get; init; }
    internal int? GrandCompanySealCap { get; init; }

    internal int? FrontlineWeeklyMatches { get; init; }

    /// <summary>Duties of the content types followed by `farm` and `endgame`.</summary>
    internal IReadOnlyDictionary<uint, DutyState> Duties { get; init; } = new Dictionary<uint, DutyState>();

    /// <summary>WorldRegionGroup of the home world (1 JP, 2 NA, 3 EU, 4 OCE), 0 when unknown.</summary>
    internal uint Region { get; init; }
}
