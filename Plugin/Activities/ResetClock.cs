// Game reset times. Every reset is fixed in UTC (the game ignores daylight saving time); only the
// way a time is shown depends on the player's time zone, which handles DST through TimeZoneInfo.

using System.Globalization;

namespace GuideFFXIVTerminal;

/// <summary>When an activity starts over.</summary>
internal enum ResetKind
{
    /// <summary>Every day at 15:00 UTC (roulettes, allied societies, Mini Cactpot, hunt bills).</summary>
    Daily,
    /// <summary>Every day at 20:00 UTC (Grand Company supply and provisioning, squadron training).</summary>
    GrandCompany,
    /// <summary>Every Tuesday at 08:00 UTC (tomestone cap, Wondrous Tails, custom deliveries, raids).</summary>
    Weekly,
    /// <summary>Weekly period that opens on Friday 08:00 UTC and ends with the weekly reset.</summary>
    FashionReport,
    /// <summary>Weekly period ending with the Jumbo Cactpot draw (Saturday, time depends on the region).</summary>
    JumboCactpot,
    /// <summary>A personal timer read from the game (treasure map, ventures…), or no reset at all.</summary>
    None,
}

/// <summary>A reset period: the activity counts as done when it was done after <see cref="Start"/>.</summary>
internal readonly record struct ResetPeriod(DateTimeOffset Start, DateTimeOffset End, bool IsOpen = true);

internal static class ResetClock
{
    private static readonly TimeSpan DailyReset = TimeSpan.FromHours(15);
    private static readonly TimeSpan GrandCompanyReset = TimeSpan.FromHours(20);
    private static readonly TimeSpan WeeklyReset = TimeSpan.FromHours(8);

    /// <summary>Period containing <paramref name="now"/>, or null for activities without a reset.</summary>
    /// <param name="region">WorldRegionGroup row of the home world (1 JP, 2 NA, 3 EU, 4 OCE), for the Jumbo Cactpot.</param>
    internal static ResetPeriod? Period(ResetKind kind, DateTimeOffset now, uint region = 0)
    {
        now = now.ToUniversalTime();
        switch (kind)
        {
            case ResetKind.Daily:
                return DailyPeriod(now, DailyReset);
            case ResetKind.GrandCompany:
                return DailyPeriod(now, GrandCompanyReset);
            case ResetKind.Weekly:
                return WeeklyPeriod(now, DayOfWeek.Tuesday, WeeklyReset);
            case ResetKind.FashionReport:
            {
                var week = WeeklyPeriod(now, DayOfWeek.Tuesday, WeeklyReset);
                var opens = week.End.AddDays(-4); // Friday 08:00 UTC
                return week with { IsOpen = now >= opens };
            }
            case ResetKind.JumboCactpot:
            {
                var (day, time) = JumboDraw(region);
                return WeeklyPeriod(now, day, time);
            }
            default:
                return null;
        }
    }

    /// <summary>Jumbo Cactpot draw time by data center region (local Saturday evening in each region).</summary>
    internal static (DayOfWeek Day, TimeSpan Time) JumboDraw(uint region) => region switch
    {
        1 => (DayOfWeek.Saturday, TimeSpan.FromHours(12)), // Japan: Saturday 21:00 JST
        2 => (DayOfWeek.Sunday, TimeSpan.FromHours(1)),    // North America: Saturday 20:00 EST
        4 => (DayOfWeek.Saturday, TimeSpan.FromHours(9)),  // Oceania: Saturday 20:00 AEDT
        _ => (DayOfWeek.Saturday, TimeSpan.FromHours(19)), // Europe (and unknown): Saturday 20:00 CET
    };

    /// <summary>Next start of a daily reset at the given UTC time of day.</summary>
    private static ResetPeriod DailyPeriod(DateTimeOffset now, TimeSpan timeOfDay)
    {
        var start = new DateTimeOffset(now.Date, TimeSpan.Zero) + timeOfDay;
        if (start > now)
            start = start.AddDays(-1);
        return new ResetPeriod(start, start.AddDays(1));
    }

    private static ResetPeriod WeeklyPeriod(DateTimeOffset now, DayOfWeek day, TimeSpan timeOfDay)
    {
        var start = new DateTimeOffset(now.Date, TimeSpan.Zero) + timeOfDay;
        start = start.AddDays(-(((int)start.DayOfWeek - (int)day + 7) % 7));
        if (start > now)
            start = start.AddDays(-7);
        return new ResetPeriod(start, start.AddDays(7));
    }

    // ── Display ──────────────────────────────────────────────────────────────

    /// <summary>Culture of the answer language, for the day and month names of local times.</summary>
    private static CultureInfo Culture => CultureInfo.GetCultureInfo(Loc.Lang switch
    {
        "en" => "en-US",
        "de" => "de-DE",
        "ja" => "ja-JP",
        _ => "fr-FR",
    });

    /// <summary>Time zone named by the terminal (IANA id such as Europe/Paris), else the system one.</summary>
    internal static TimeZoneInfo Zone(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // Unknown on this system (Wine may lack IANA names): fall back to the local zone.
            }
        return TimeZoneInfo.Local;
    }

    /// <summary>"mar. 2 déc. 09:00 (dans 4 j 21 h)" in the player's time zone.</summary>
    internal static string Format(DateTimeOffset when, DateTimeOffset now, TimeZoneInfo zone)
    {
        var delay = when - now;
        // "maintenant" only within about a minute; an older date is reported as past.
        var relative = delay > TimeSpan.FromMinutes(-1) && delay <= TimeSpan.Zero ? Loc.T("maintenant")
            : delay <= TimeSpan.Zero ? Loc.F("il y a {0}", Duration(-delay))
            : Loc.F("dans {0}", Duration(delay));
        return $"{Local(when, zone)} ({relative})";
    }

    /// <summary>"mar. 2 déc. 09:00" in the player's time zone.</summary>
    internal static string Local(DateTimeOffset when, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(when, zone).ToString("ddd d MMM HH:mm", Culture);

    internal static string Duration(TimeSpan delay)
    {
        if (delay.TotalMinutes < 60)
            return Loc.F("{0} min", Math.Max(1, (int)Math.Ceiling(delay.TotalMinutes)));
        if (delay.TotalHours < 24)
            return Loc.F("{0} h {1:00}", (int)delay.TotalHours, delay.Minutes);
        return Loc.F("{0} j {1} h", (int)delay.TotalDays, delay.Hours);
    }

    /// <summary>UTC offset label of a moment, e.g. "UTC+1" or "UTC+2" in summer.</summary>
    internal static string OffsetLabel(DateTimeOffset when, TimeZoneInfo zone)
    {
        var offset = zone.GetUtcOffset(when);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        offset = offset.Duration();
        return offset.Minutes == 0 ? $"UTC{sign}{offset.Hours}" : $"UTC{sign}{offset.Hours}:{offset.Minutes:00}";
    }
}
