// `chasse` command: targets of the mark bills currently held, and where they may be.

using System.Numerics;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record HuntTarget(string Bill, string Name, int Kills, int Needed, uint TerritoryId, uint MapId,
    string? Fate, MapPin[] Pins, string[] SpawnZones, uint RewardId = 0);

/// <summary>`Data` of `chasse`: bills with their targets; <see cref="Carte"/> is set when the game map was opened.</summary>
/// <summary>
/// Target of a bill. <c>Recompenses</c> (MobHuntReward) is null when the sheet has no reward; <c>Monnaie</c> and
/// <c>Marchands</c> describe the hunt currency. Each point has a <c>nature</c>: "possible" or "observé".
/// </summary>
internal sealed record HuntTargetData(string Nom, string? Zone, int Tues, int Requis, string? Alea, MapPoint[] Points,
    HuntRewardData? Recompenses = null, HuntCurrencyData? Monnaie = null, HuntMerchantData[]? Marchands = null);
/// <summary>Bill: <c>Recompenses</c> is the sum over its targets.</summary>
internal sealed record HuntBillData(string Nom, HuntTargetData[] Cibles,
    HuntRewardData? Recompenses = null, HuntCurrencyData? Monnaie = null, HuntMerchantData[]? Marchands = null);
internal sealed record HuntData(HuntBillData[] Billets, MapData? Carte);

internal sealed class HuntGuide(GameCatalog data, ICharacter character)
{
    /// <summary>MobHuntOrderType.Type of elite mark bills.</summary>
    private const byte EliteBill = 2;

    internal GuideReply Run()
    {
        var targets = Targets().ToArray();
        if (character.HuntBills.Count == 0)
            return new GuideReply(true, [Loc.T("Aucun billet de chasse en cours. Les billets s’obtiennent auprès des bureaux de chasse (Grande Compagnie, Ishgard, Kugane, Cristarium, Vieil Sharlayan, Tuliyollal).")])
            {
                Data = new HuntData([], null),
            };
        var lines = new List<string> { Loc.F("Chasse en cours · {0} billet(s)", character.HuntBills.Count) };
        foreach (var bill in targets.GroupBy(target => target.Bill))
        {
            var left = bill.Where(target => target.Kills < target.Needed).ToArray();
            lines.Add(Loc.F("{0} — {1}/{2} cible(s) terminée(s)", bill.Key, bill.Count() - left.Length, bill.Count()));
            foreach (var target in bill)
            {
                var state = target.Kills >= target.Needed ? Loc.T("terminée") : $"{target.Kills}/{target.Needed}";
                var zone = data.Zone(target.TerritoryId) ?? Loc.T("zone inconnue");
                lines.Add(Loc.F("  - {0} · {1} · {2}", target.Name, state, zone));
                if (target.Kills >= target.Needed)
                    continue;
                if (target.Fate is { } fate)
                    lines.Add(Loc.F("    N’apparaît que pendant l’ALÉA « {0} ».", fate));
                foreach (var pin in target.Pins.Take(6))
                    lines.Add(Loc.F("    Peut se trouver ici : {0}.", pin.Label));
                if (target.Pins.Length > 6)
                    lines.Add(Loc.F("    … et {0} autre(s) point(s) relevé(s).", target.Pins.Length - 6));
                var others = target.SpawnZones.Where(name => name != zone).ToArray();
                if (others.Length > 0)
                    lines.Add(Loc.F("    Aussi relevé ailleurs : {0}.", string.Join(", ", others)));
                if (target.Pins.Length == 0 && target.Fate is null)
                    lines.Add(Loc.T("    Position précise non répertoriée. La carte du billet en jeu montre la zone d’apparition."));
            }
        }
        lines.Add(Loc.T("Pour afficher les cibles restantes sur la carte : carte chasse."));
        var rewards = HuntRewards.For(data);
        var bills = targets.GroupBy(target => target.Bill).Select(bill =>
        {
            var cibles = bill.Select(target =>
            {
                var reward = rewards.Of(target.RewardId);
                return new HuntTargetData(target.Name, data.Zone(target.TerritoryId), target.Kills, target.Needed, target.Fate,
                    target.Pins.Select(pin => StructuredPoints.Point(data, pin)).ToArray(),
                    reward?.Reward, reward?.Currency, reward?.Currency is { } currency ? rewards.Merchants(currency.Id) : null);
            }).ToArray();
            var known = cibles.Where(target => target.Recompenses is not null).ToArray();
            var currencies = cibles.Select(target => target.Monnaie).OfType<HuntCurrencyData>().Distinct().ToArray();
            return new HuntBillData(bill.Key, cibles,
                known.Length == 0 ? null : new HuntRewardData(known.Sum(target => target.Recompenses!.Experience),
                    known.Sum(target => target.Recompenses!.Gils), known.Sum(target => target.Recompenses!.QuantiteMonnaie)),
                currencies.Length == 1 ? currencies[0] : null,
                currencies.Length == 1 ? rewards.Merchants(currencies[0].Id) : null);
        }).ToArray();
        return new GuideReply(true, lines) { Data = new HuntData(bills, null) };
    }

    internal IEnumerable<HuntTarget> Targets()
    {
        var types = data.Sheet<MobHuntOrderType>();
        var orders = data.Subrows<MobHuntOrder>().ToLookup(row => row.RowId);
        var maps = data.Sheet<Map>();
        foreach (var bill in character.HuntBills)
        {
            var type = types.GetRowOrDefault(bill.OrderType);
            var billName = data.Sheet<EventItem>().GetRowOrDefault(type?.EventItem.RowId ?? 0)?.Name.ExtractText() is { Length: > 0 } item ? item : Loc.F("Billet de chasse #{0}", bill.OrderType);
            foreach (var order in orders[bill.OrderRow].OrderBy(row => row.SubrowId))
            {
                if (order.Target.ValueNullable is not { } target)
                    continue;
                var name = data.Sheet<BNpcName>().GetRowOrDefault(target.Name.RowId)?.Singular.ExtractText() is { Length: > 0 } mob ? mob : Loc.F("Cible #{0}", target.RowId);
                var map = maps.GetRowOrDefault(target.Map.RowId);
                var territory = map?.TerritoryType.RowId ?? 0;
                var kills = order.SubrowId < bill.Kills.Length ? bill.Kills[order.SubrowId] : 0;
                var pins = new List<MapPin>();
                string? fateName = null;
                if (data.Sheet<Fate>().GetRowOrDefault(target.FATE.RowId) is { RowId: > 0 } fate)
                {
                    fateName = fate.Name.ExtractText();
                    if (data.Sheet<Level>().GetRowOrDefault(fate.Location) is { } level && level.Territory.RowId > 0)
                        pins.Add(data.Pin(level, Loc.F("ALÉA {0}", fateName)) with { Icon = MapIcons.Fate, Nature = "possible" });
                }
                var spawns = data.Supplemental.SpawnPositions(target.Name.RowId).ToArray();
                // Spawn records are single sightings: keep points at least 2 map units apart.
                var kept = new List<Vector2>();
                foreach (var spawn in spawns.Where(spawn => spawn.TerritoryId == territory || territory == 0))
                {
                    if (kept.Any(point => Vector2.Distance(point, spawn.Position) < 2f) || kept.Count >= MapGuide.MaxPins)
                        continue;
                    kept.Add(spawn.Position);
                    if (data.MapToWorld(spawn.TerritoryId, spawn.Position) is { } world && data.Pin(spawn.TerritoryId, world, name, 40) is { } pin)
                        pins.Add(pin with { Icon = fateName is not null ? MapIcons.Fate : type?.Type == EliteBill ? MapIcons.EliteHunt : MapIcons.Hunt, Nature = "observé" });
                }
                // Elite bills target B-rank marks, which appear on a fixed set of spawn points per zone.
                if (type?.Type == EliteBill && pins.Count <= 1)
                    foreach (var point in HuntSpawns.For(territory, 'B').Take(MapGuide.MaxPins))
                        if (data.MapToWorld(territory, point.MapPosition) is { } world &&
                            data.Pin(territory, world, Loc.F("{0} · point d’apparition possible", name), 40) is { } pin)
                            pins.Add(pin with { Icon = MapIcons.EliteHunt, Nature = "possible" });
                var zones = data.Supplemental.SpawnZones(target.Name.RowId).Select(data.Zone).OfType<string>().Distinct().ToArray();
                yield return new HuntTarget(billName, name, kills, order.NeededKills, territory, map?.RowId ?? 0, fateName, pins.ToArray(), zones, order.MobHuntReward.RowId);
            }
        }
    }
}
