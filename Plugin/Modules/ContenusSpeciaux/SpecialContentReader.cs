// Game-thread part of the special content and seasonal event commands.
// Only plain fields and read-only getters are used; every part is optional.

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class SpecialContentModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => SpecialContentReader.Read(context);
}

internal sealed partial class SeasonalEventsModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => SpecialContentReader.Read(context);
}

internal static unsafe class SpecialContentReader
{
    internal static SpecialSnapshot Read(GameReadContext context)
    {
        var main = GameMain.Instance();
        var use = main is null ? 0u : (uint)main->CurrentTerritoryIntendedUseId;
        SpecialReading? live = null;
        try
        {
            live = use switch
            {
                41 => Eureka(),
                48 => Bozja(),
                61 => Crescent(context),
                49 => Island(),
                60 => Cosmic(),
                _ => null,
            };
        }
        catch (Exception error) when (error is InvalidOperationException or NullReferenceException or AccessViolationException)
        {
            live = null;
        }
        var festivals = new List<(ushort, ushort)>();
        if (main is not null)
            foreach (var festival in main->ActiveFestivals)
                if (festival.Id != 0)
                    festivals.Add((festival.Id, festival.Phase));
        return new SpecialSnapshot(use, live, festivals);
    }

    private static SpecialReading Reading(params (string Label, string Value)[] values) => new()
    {
        Time = DateTimeOffset.UtcNow,
        Values = values.Where(value => value.Value.Length > 0).Select(value => new[] { value.Label, value.Value }).ToList(),
    };

    private static string Progress(uint current, uint needed) => needed > 0 ? $"{current:N0}/{needed:N0}".Replace(' ', ' ') : "";

    private static SpecialReading? Eureka()
    {
        var director = EventFramework.Instance() is null ? null : EventFramework.Instance()->GetPublicContentDirector();
        if (director is null)
            return null;
        var eureka = (PublicContentEureka*)director;
        return Reading(
            ("Niveau élémentaire", eureka->GetCurrentLevel().ToString()),
            ("Expérience élémentaire", Progress(eureka->State.CurrentExperience, eureka->State.NeededExperience)),
            ("Magicite chargée", eureka->State.Magicite > 0 ? eureka->State.Magicite.ToString() : ""),
            ("Affinités (feu, glace, vent, terre, foudre, eau)",
                $"{eureka->State.Fire}, {eureka->State.Ice}, {eureka->State.Wind}, {eureka->State.Earth}, {eureka->State.Lightning}, {eureka->State.Water}"));
    }

    private static SpecialReading? Bozja()
    {
        var director = EventFramework.Instance() is null ? null : EventFramework.Instance()->GetPublicContentDirector();
        if (director is null)
            return null;
        var bozja = (PublicContentBozja*)director;
        return Reading(("Expérience de la Résistance (mémoires)", Progress(bozja->State.CurrentExperience, bozja->State.NeededExperience)));
    }

    private static SpecialReading? Crescent(GameReadContext context)
    {
        var crescent = PublicContentOccultCrescent.GetInstance();
        if (crescent is null || !crescent->StateLoaded)
            return null;
        var state = crescent->State;
        var job = context.Data.Sheet<MKDSupportJob>().GetRowOrDefault(state.CurrentSupportJob)?.Name.ExtractText();
        return Reading(
            ("Niveau de savoir", crescent->GetCurrentLevel().ToString()),
            ("Savoir", Progress(state.CurrentKnowledge, state.NeededKnowledge)),
            ("Job de soutien actuel", string.IsNullOrEmpty(job) ? "" : job),
            ("Pièces d’argent", state.Silver.ToString()),
            ("Pièces d’or", state.Gold.ToString()));
    }

    private static SpecialReading? Island()
    {
        var island = MJIManager.Instance();
        if (island is null || island->IslandState.CurrentRank == 0)
            return null;
        return Reading(
            ("Rang de l’île", island->IslandState.CurrentRank.ToString()),
            ("Expérience de l’île", island->IslandState.CurrentXP.ToString("N0").Replace(' ', ' ')),
            ("Développement du village", island->IslandState.VillageDevelopmentLevel.ToString()));
    }

    private static SpecialReading? Cosmic()
    {
        var cosmic = WKSManager.Instance();
        if (cosmic is null || !cosmic->IsLoaded)
            return null;
        return Reading(
            ("Rang de mission en cours", cosmic->CurrentRank.ToString()),
            ("Score de la mission en cours", cosmic->CurrentScore > 0 ? cosmic->CurrentScore.ToString("N0").Replace(' ', ' ') : ""),
            ("Niveau de développement du chantier", cosmic->DevGrade.ToString()),
            ("Objets collectés (total)", cosmic->CollectedTotal.ToString()));
    }
}
