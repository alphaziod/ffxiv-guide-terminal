// Exploration tool: queries the game sheets and runs the guide with a character described in JSON.
using System.Text.Json;
using GuideFFXIVTerminal;
using Lumina;
using Lumina.Excel.Sheets;

using var game = new GameData(args[0]);
var catalog = new GameCatalog(game, Environment.GetEnvironmentVariable("PROBE_SUPPLEMENTAL"));
var quests = catalog.Sheet<Quest>();
var command = args[1];
var rest = args.Skip(2).ToArray();
switch (command)
{
    case "shops":
    {
        // Distribution of SpecialShop currency kinds and cost item ids.
        var itemSheet = catalog.Sheet<Item>();
        var stats = new Dictionary<string, int>();
        foreach (var shop in catalog.Sheet<SpecialShop>())
            foreach (var entry in shop.Item)
                foreach (var cost in entry.ItemCosts)
                    if (cost.ItemCost.RowId > 0 && cost.CurrencyCost > 0)
                    {
                        var key = $"use={shop.UseCurrencyType} cost={cost.ItemCost.RowId}:{itemSheet.GetRowOrDefault(cost.ItemCost.RowId)?.Name.ExtractText()}";
                        stats[key] = stats.GetValueOrDefault(key) + 1;
                    }
        foreach (var entry in stats.OrderByDescending(entry => entry.Value).Take(70))
            Console.WriteLine($"{entry.Value,5} {entry.Key}");
        foreach (var raw in rest)
            if (catalog.Sheet<ENpcResident>().Where(npc => QuestGraph.Normalize(npc.Singular.ExtractText()).Contains(QuestGraph.Normalize(raw))).Take(5) is var npcs)
                foreach (var npc in npcs)
                    Console.WriteLine($"npc '{raw}': {npc.RowId} {npc.Singular.ExtractText()}");
        foreach (var currency in catalog.Sheet<CurrencyScripConvert>().Take(0)) { }
        break;
    }
    case "byissuer":
        foreach (var raw in rest)
            foreach (var quest in quests.Where(row => row.IssuerStart.RowId == uint.Parse(raw)))
                Console.WriteLine($"{raw}: {quest.RowId} {quest.Name.ExtractText()} id={quest.Id.ExtractText()} lvl={quest.ClassJobLevel[0]} repeat={quest.IsRepeatable}");
        break;
    case "cfcname":
        foreach (var raw in rest)
            foreach (var row in catalog.Sheet<ContentFinderCondition>().Where(row => QuestGraph.Normalize(row.Name.ExtractText()).Contains(QuestGraph.Normalize(raw))))
                Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} type={row.ContentType.RowId} quest={row.UnlockCriteria.RowId}:{quests.GetRowOrDefault(row.UnlockCriteria.RowId)?.Name.ExtractText()} ut={row.UnlockType} lvl={row.ClassJobLevelRequired} ilvl={row.ItemLevelRequired} ex={row.RequiredExVersion.RowId}");
        break;
    case "audit09":
    {
        var itemSheet = catalog.Sheet<Item>();
        string I(uint id) => itemSheet.GetRowOrDefault(id)?.Name.ExtractText() ?? $"#{id}";
        Console.WriteLine("# roulettes");
        foreach (var row in catalog.Sheet<ContentRoulette>().Where(row => !row.Name.IsEmpty && row.CompletionArrayIndex >= 0))
            Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} openRule={row.OpenRule.RowId} type={row.OpenRule.ValueNullable?.Type} dutyReq={row.OpenRule.ValueNullable?.HasDutyRequirements} cat={row.ClassJobCategory.RowId} contentType={row.ContentType.RowId} dutyType={row.DutyType}");
        var cfc = catalog.Sheet<ContentFinderCondition>().Where(row => !row.Name.IsEmpty).ToArray();
        Console.WriteLine($"cfc mentor={cfc.Count(row => row.MentorRoulette)} leveling={cfc.Count(row => row.LevelingRoulette)} expert={cfc.Count(row => row.ExpertRoulette)} lvlcap={cfc.Count(row => row.LevelCapRoulette)}");
        Console.WriteLine("# deep dungeons / treasure");
        foreach (var row in cfc.Where(row => row.ContentType.RowId is 21 or 9).Take(80))
            Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} type={row.ContentType.RowId} critQuest={quests.GetRowOrDefault(row.UnlockCriteria.RowId)?.Name.ExtractText()} crit={row.UnlockCriteria.RowId}/{row.UnlockCriteria2.RowId} ut={row.UnlockType}/{row.UnlockType2} lvl={row.ClassJobLevelRequired} content={row.Content.RowId} finder={row.IsInDutyFinder}");
        Console.WriteLine("# satisfaction");
        foreach (var row in catalog.Sheet<SatisfactionNpc>().Where(row => row.Npc.RowId > 0))
            Console.WriteLine($"{row.RowId} npc={row.Npc.RowId} {catalog.Sheet<ENpcResident>().GetRowOrDefault(row.Npc.RowId)?.Singular.ExtractText()} quest={row.QuestRequired.RowId}:{quests.GetRowOrDefault(row.QuestRequired.RowId)?.Name.ExtractText()} lvl={row.LevelUnlock} perWeek={row.DeliveriesPerWeek}");
        Console.WriteLine("# tomestones");
        foreach (var row in catalog.Sheet<Tomestones>())
            Console.WriteLine($"{row.RowId} weekly={row.WeeklyLimit} items={string.Join(",", catalog.Sheet<TomestonesItem>().Where(t => t.Tomestones.RowId == row.RowId && t.Item.RowId > 0).Select(t => I(t.Item.RowId)))}");
        Console.WriteLine("# treasure ranks");
        foreach (var row in catalog.Sheet<TreasureHuntRank>().Where(row => row.ItemName.RowId > 0))
            Console.WriteLine($"{row.RowId} item={row.ItemName.RowId}:{I(row.ItemName.RowId)} key={row.KeyItemName.RowId} party={row.MaxPartySize}");
        Console.WriteLine("# hunts");
        foreach (var row in catalog.Sheet<MobHuntOrderType>())
            Console.WriteLine($"{row.RowId} type={row.Type} quest={row.Quest.RowId}:{quests.GetRowOrDefault(row.Quest.RowId)?.Name.ExtractText()} item={row.EventItem.RowId} amount={row.OrderAmount}");
        Console.WriteLine("# tribes");
        foreach (var row in catalog.Sheet<BeastTribe>().Where(row => !row.Name.IsEmpty))
            Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} exp={row.Expansion.RowId} min={row.MinLevel} max={row.MaxRank} currency={I(row.CurrencyItem.RowId)} lvl={row.Level}");
        Console.WriteLine($"# contentsnote {catalog.Sheet<ContentsNote>().Count(row => !row.Name.IsEmpty)}");
        foreach (var row in catalog.Sheet<ContentsNote>().Where(row => !row.Name.IsEmpty).Take(6))
            Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} amount={row.RequiredAmount} unlock={row.ReqUnlock} lvl={row.LevelUnlock} type={row.ContentType}");
        foreach (var name in rest)
            foreach (var quest in quests.Where(row => QuestGraph.Normalize(row.Name.ExtractText()).Contains(QuestGraph.Normalize(name))).Take(8))
                Console.WriteLine($"quest '{name}': {quest.RowId} {quest.Name.ExtractText()} lvl={quest.ClassJobLevel[0]} start={catalog.StartingPoint(quest)}");
        break;
    }
    case "roulettes":
        foreach (var row in catalog.Sheet<ContentRoulette>().Where(row => !row.Name.IsEmpty))
            Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} | finder={row.IsInDutyFinder} gs={row.IsGoldSaucer} pvp={row.IsPvP} lvl={row.RequiredLevel} ex={row.RequiredExVersion.RowId} idx={row.CompletionArrayIndex} tome={row.RewardTomeA}/{row.RewardTomeB}/{row.RewardTomeC}");
        break;
    case "contenttypes":
        foreach (var row in catalog.Sheet<ContentType>())
            Console.WriteLine($"{row.RowId} {row.Name.ExtractText()} duties={catalog.Sheet<ContentFinderCondition>().Count(duty => duty.ContentType.RowId == row.RowId && !duty.Name.IsEmpty)}");
        break;
    case "tomestones":
        foreach (var row in catalog.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0))
            Console.WriteLine($"{row.RowId} item={row.Item.RowId} {catalog.Sheet<Item>().GetRowOrDefault(row.Item.RowId)?.Name.ExtractText()} tomestones={row.Tomestones.RowId} slot={row.CurrencyInventorySlot}");
        break;
    case "items":
        foreach (var raw in rest)
            if (catalog.Sheet<Item>().GetRowOrDefault(uint.Parse(raw)) is { } item)
                Console.WriteLine($"{item.RowId} {item.Name.ExtractText()} stack={item.StackSize} cat={item.ItemUICategory.RowId}");
        break;
    case "worlds":
        foreach (var world in catalog.Sheet<World>().Where(world => world.IsPublic))
            Console.WriteLine($"{world.RowId} {world.Name.ExtractText()} dc={world.DataCenter.RowId} region={world.DataCenter.ValueNullable?.Region}");
        break;
    case "quest":
        foreach (var raw in rest)
        {
            var id = uint.Parse(raw); if (id < 65536) id += 65536;
            var q = quests.GetRow(id);
            var icon = catalog.Sheet<EventIconType>().GetRowOrDefault(q.EventIconType.RowId);
            Console.WriteLine($"#{id} {q.Name.ExtractText()} | id={q.Id.ExtractText()} genre={q.JournalGenre.RowId}:{q.JournalGenre.ValueNullable?.Name.ExtractText()} exp={q.Expansion.RowId}");
            Console.WriteLine($"  prev={string.Join(",", q.PreviousQuest.Select(p => p.RowId))} join={q.PreviousQuestJoin} lock={string.Join(",", q.QuestLock.Select(p => p.RowId))} lockjoin={q.QuestLockJoin}");
            Console.WriteLine($"  lvl={string.Join(",", q.ClassJobLevel)} cat0={q.ClassJobCategory0.RowId}:{q.ClassJobCategory0.ValueNullable?.Name.ExtractText()} cat1={q.ClassJobCategory1.RowId} jobReq={q.ClassJobRequired.RowId} lvlMax={q.LevelMax} unlockJob={q.ClassJobUnlock.RowId}");
            Console.WriteLine($"  gc={q.GrandCompany.RowId} gcRank={q.GrandCompanyRank.RowId} tribe={q.BeastTribe.RowId} rank={q.BeastReputationRank.RowId} rep={q.BeastReputationValue} festival={q.Festival.RowId} daily={q.DailyQuestPool} repeat={q.IsRepeatable} hideOffer={q.HideOfferIcon} house={q.IsHouseRequired} mount={q.MountRequired.RowId} bell={q.BellStart}-{q.BellEnd} instances={string.Join(",", q.InstanceContent.Select(i => i.RowId))} join={q.InstanceContentJoin} type={q.Type}");
            Console.WriteLine($"  icon={q.EventIconType.RowId} map={icon?.MapIconAvailable} npc={icon?.NpcIconAvailable} start={catalog.StartingPoint(q)}");
            Console.WriteLine("  script: " + string.Join(" ", q.QuestParams.Where(p => !p.ScriptInstruction.IsEmpty).Select(p => $"{p.ScriptInstruction.ExtractText()}={p.ScriptArg}")));
        }
        break;
    case "find":
        foreach (var node in GuideFFXIVTerminal.Guide.Matches(catalog.Graph.Quests.Values, n => n.Name, string.Join(" ", rest)).Take(40))
            Console.WriteLine(catalog.Graph.Display(node.Id));
        break;
    case "children":
        foreach (var raw in rest)
        {
            var id = uint.Parse(raw);
            foreach (var q in quests.Where(q => q.PreviousQuest.Any(p => p.RowId == id) || q.QuestLock.Any(p => p.RowId == id)))
                Console.WriteLine($"{catalog.Graph.Display(q.RowId)} prev={string.Join(",", q.PreviousQuest.Select(p => p.RowId))} lock={string.Join(",", q.QuestLock.Select(p => p.RowId))}");
        }
        break;
    case "item":
        var sheet = catalog.Sheet<Item>();
        var items = uint.TryParse(rest[0], out var itemId) ? sheet.Where(i => i.RowId == itemId).ToArray()
            : GuideFFXIVTerminal.Guide.Matches(sheet, i => i.Name.ExtractText(), string.Join(" ", rest)).Take(30).ToArray();
        foreach (var i in items)
            Console.WriteLine($"#{i.RowId} {i.Name.ExtractText()} ui={i.ItemUICategory.RowId} search={i.ItemSearchCategory.RowId} untradable={i.IsUntradable} low={i.PriceLow} mid={i.PriceMid}");
        break;
    case "gather":
    {
        var itemId2 = uint.Parse(rest[0]);
        var gi = catalog.Sheet<GatheringItem>().Where(r => r.Item.RowId == itemId2).Select(r => r.RowId).ToHashSet();
        Console.WriteLine("gatheringItems=" + string.Join(",", gi));
        var bases = catalog.Sheet<GatheringPointBase>().Where(r => r.Item.Any(e => gi.Contains(e.RowId))).ToArray();
        Console.WriteLine("bases=" + string.Join(",", bases.Select(b => $"{b.RowId}(lvl{b.GatheringLevel}, items {string.Join("/", b.Item.Select(i => i.RowId + (i.Is<GatheringItem>() ? "g" : "?")))})")));
        var exp = catalog.Sheet<ExportedGatheringPoint>();
        foreach (var b in bases)
        {
            var e = exp.GetRowOrDefault(b.RowId);
            Console.WriteLine($" base {b.RowId}: exported={(e is { } x ? $"{x.X},{x.Y} r{x.Radius} type{x.GatheringType.RowId}" : "absent")}");
            foreach (var gp in catalog.Sheet<GatheringPoint>().Where(p => p.GatheringPointBase.RowId == b.RowId).Take(3))
                Console.WriteLine($"   point {gp.RowId} terr={gp.TerritoryType.RowId} place={gp.PlaceName.ValueNullable?.Name.ExtractText()} coords={(e is { } y ? catalog.Coordinates(catalog.Sheet<TerritoryType>().GetRow(gp.TerritoryType.RowId).Map.RowId, new System.Numerics.Vector2(y.X, y.Y)) : "")}");
        }
        break;
    }
    case "fish":
    {
        var itemId3 = uint.Parse(rest[0]);
        foreach (var spot in catalog.Sheet<FishingSpot>().Where(s => s.Item.Any(f => f.RowId == itemId3)))
        {
            var map = catalog.Sheet<TerritoryType>().GetRowOrDefault(spot.TerritoryType.RowId)?.Map.RowId ?? 0;
            Console.WriteLine($"spot {spot.RowId} {spot.PlaceName.ValueNullable?.Name.ExtractText()} terr={spot.TerritoryType.RowId} X={spot.X} Z={spot.Z} r={spot.Radius} asWorld={catalog.Coordinates(map, new System.Numerics.Vector2(spot.X, spot.Z))}");
            if (catalog.Sheet<Map>().GetRowOrDefault(map) is { } m)
            {
                var scale = m.SizeFactor / 100f;
                Console.WriteLine($"   asMarker world=({(spot.X - 1024f) / scale - m.OffsetX:F1},{(spot.Z - 1024f) / scale - m.OffsetY:F1}) -> {catalog.Coordinates(map, new System.Numerics.Vector2((spot.X - 1024f) / scale - m.OffsetX, (spot.Z - 1024f) / scale - m.OffsetY))}");
            }
        }
        break;
    }
    case "recipes":
    {
        var ing = uint.Parse(rest[0]);
        var idx = catalog.Crafts;
        Console.WriteLine($"byIngredient={idx.ByIngredient[ing].Count()} byResult={idx.ByResult[ing].Count()}");
        foreach (var r in idx.ByIngredient[ing].Take(10))
            Console.WriteLine($"recipe {r.RowId} -> {r.ItemResult.RowId} {r.ItemResult.ValueNullable?.Name.ExtractText()} ingredients={string.Join(",", r.Ingredient.Select((x, i) => $"{x.RowId}x{r.AmountIngredient[i]}"))}");
        foreach (var r in catalog.Sheet<Recipe>().Where(r => r.Ingredient.Any(x => x.RowId == ing)).Take(3))
            Console.WriteLine($"scan recipe {r.RowId} -> {r.ItemResult.RowId}");
        break;
    }
    case "hunttypes":
        foreach (var t in catalog.Sheet<MobHuntOrderType>())
            Console.WriteLine($"{t.RowId} type={t.Type} start={t.OrderStart.RowId} amount={t.OrderAmount} item={t.EventItem.ValueNullable?.Name.ExtractText()} quest={t.Quest.RowId}");
        break;
    case "bench":
    {
        var benchChar = ProbeCharacter.Load(Environment.GetEnvironmentVariable("PROBE_CHAR"));
        var benchGuide = new GuideFFXIVTerminal.Guide(catalog, benchChar, new FakeMarket(), new FakeMap());
        var runs = new (string Mode, string Query, string? Colour, string? Cible)[]
        {
            ("zone", "toutes", null, null), ("zone", "toutes", "bleue", null), ("zone", "Forêt centrale", null, null),
            ("zone", "", "rouge", null), ("vol", "", null, null), ("vol", "Steppe d'Azim", null, null),
            ("quete", "65757", null, null), ("suite", "Hildibrand", null, null), ("journal", "", null, null),
            ("objet", "Minerai de cuivre", null, null), ("objet", "Celata pillée", null, null),
            ("objectif", "Sastasha", null, null), ("butin", "Sastasha", null, null), ("chasse", "", null, null),
            ("carte", "Minerai de cuivre", null, "objet"), ("carte", "ici", null, "vents"), ("vente", "", null, null),
            ("transfo", "", null, null), ("zone", "toutes", "bleue", null), ("objet", "Lingot de cuivre", null, null),
            ("collection", "", null, null), ("collection", "montures", null, null), ("hauts-faits", "", null, null),
            ("exploration", "", null, null), ("peche", "", null, null), ("mage-bleu", "", null, null), ("triple-triade", "", null, null),
            ("allies", "", null, null), ("compagnie", "", null, null), ("reliques", "", null, null), ("mirage", "Celata", null, null),
            ("eureka", "", null, null), ("evenements", "", null, null), ("vendeur", "Minerai de cuivre", null, null),
            ("quotidien", "", null, null), ("hebdo", "", null, null), ("priorites", "", null, null), ("contenus", "", null, null),
            ("collection", "montures", null, null), ("exploration", "", null, null), ("allies", "", null, null),
        };
        foreach (var run in runs)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            var result = benchGuide.Run(new GuideRequest(1, run.Mode, run.Query, run.Colour, null, null, run.Cible));
            Console.WriteLine($"{watch.ElapsedMilliseconds,6} ms · cpu {(System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds,6:F0} ms · {run.Mode} {run.Cible} {run.Query} {run.Colour} · {(result.Ok ? "ok" : "erreur")} · {result.Lines.Count} lignes");
        }
        break;
    }
    case "symbols":
        foreach (var m in catalog.Sheet<MapSymbol>())
            Console.WriteLine($"{m.RowId} icon={m.Icon} place={catalog.Place(m.PlaceName.RowId)}");
        foreach (var g in catalog.Sheet<GatheringType>())
            Console.WriteLine($"gathering {g.RowId} {g.Name.ExtractText()} main={g.IconMain} off={g.IconOff}");
        break;
    case "iconfile":
        foreach (var raw in rest)
        {
            var icon = uint.Parse(raw);
            var path = $"ui/icon/{icon / 1000 * 1000:000000}/{icon:000000}.tex";
            Console.WriteLine($"{icon}: {(game.FileExists(path) ? "existe" : "absent")} {path}");
        }
        break;
    case "iconsheet":
    {
        // Contact sheet of the requested icons (64 px each), as PNG.
        var ids = rest.Skip(1).Select(uint.Parse).ToArray();
        const int cell = 64;
        var width = cell * Math.Min(8, ids.Length);
        var height = cell * ((ids.Length + 7) / 8);
        var canvas = new byte[width * height * 4];
        for (var n = 0; n < ids.Length; n++)
        {
            var tex = game.GetFile<Lumina.Data.Files.TexFile>($"ui/icon/{ids[n] / 1000 * 1000:000000}/{ids[n]:000000}.tex");
            if (tex is null) continue;
            var data = tex.ImageData; // BGRA
            int w = tex.Header.Width, h = tex.Header.Height;
            var ox = n % 8 * cell; var oy = n / 8 * cell;
            for (var y = 0; y < cell; y++)
                for (var x = 0; x < cell; x++)
                {
                    var sx = x * w / cell; var sy = y * h / cell;
                    var si = (sy * w + sx) * 4; var di = ((oy + y) * width + ox + x) * 4;
                    var a = data[si + 3];
                    // light grey background to show transparency
                    byte Blend(byte c) => (byte)((c * a + 200 * (255 - a)) / 255);
                    canvas[di] = Blend(data[si + 2]); canvas[di + 1] = Blend(data[si + 1]); canvas[di + 2] = Blend(data[si]); canvas[di + 3] = 255;
                }
        }
        WritePng(rest[0], width, height, canvas);
        break;
    }
    case "sweep":
    {
        // Sweep: every quest, zone, flight region and a sample of items, looking for exceptions.
        var who = ProbeCharacter.Load(Environment.GetEnvironmentVariable("PROBE_CHAR"));
        var failures = new List<string>();
        var count = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Try(string mode, string query, string? colour = null, string? cible = null)
        {
            count++;
            try
            {
                var reply = new GuideFFXIVTerminal.Guide(catalog, who, new FakeMarket(), new FakeMap()).Run(new GuideRequest(1, mode, query, colour, null, null, cible));
                if (reply.Lines.Count == 0) failures.Add($"{mode} {cible} {query}: réponse vide");
                if (reply.Lines.Any(line => line.Contains("Quête #") && line.Contains("introuvable") is false && line.Contains("#0]"))) failures.Add($"{mode} {query}: référence #0");
            }
            catch (Exception error) { failures.Add($"{mode} {cible} {query}: {error.GetType().Name} {error.Message}"); }
        }
        foreach (var id in catalog.Graph.Quests.Keys) { Try("quete", id.ToString()); }
        Console.WriteLine($"quêtes : {count} en {watch.ElapsedMilliseconds} ms");
        foreach (var id in catalog.Graph.Quests.Keys.Where((_, i) => i % 7 == 0)) Try("carte", id.ToString(), null, "quete");
        foreach (var territory in catalog.Zones.TerritoryIds) { var name = catalog.Zone(territory); if (name is not null) { Try("zone", name); Try("zone", name, "bleue"); Try("zone", name, "rouge"); } }
        foreach (var region in catalog.Flights.Regions) foreach (var t in region.TerritoryIds) { var name = catalog.Zone(t); if (name is not null) { Try("vol", name); Try("carte", name, null, "vents"); } }
        var allItems = catalog.Sheet<Item>().Where(i => i.RowId > 0 && i.Name.ExtractText().Length > 0).Select(i => i.RowId).ToArray();
        var random = new Random(42);
        for (var n = 0; n < 400; n++) { var id = allItems[random.Next(allItems.Length)]; Try("objet", id.ToString()); Try("carte", id.ToString(), null, "objet"); Try("transfo", id.ToString()); }
        foreach (var genre in catalog.Sheet<JournalGenre>().Where(g => g.Name.ExtractText().Length > 0).Take(400)) Try("suite", genre.Name.ExtractText());
        foreach (var cfc in catalog.Sheet<ContentFinderCondition>().Where(c => c.Name.ExtractText().Length > 0).Where((_, i) => i % 5 == 0)) { Try("objectif", cfc.Name.ExtractText()); Try("butin", cfc.Name.ExtractText()); }
        foreach (var q in new[] { "", "toutes", "ici", "???", "a", "zzz", "Noscea", "#", "0", "-1", "65536", "4294967295" }) { Try("zone", q); Try("vol", q); Try("quete", q); Try("objet", q); Try("carte", q, null, "objet"); Try("carte", q, null, "quete"); Try("carte", q, null, "vents"); Try("transfo", q); Try("suite", q); Try("objectif", q); }
        Try("zone", "toutes"); Try("zone", "toutes", "bleue"); Try("vente", ""); Try("transfo", ""); Try("chasse", ""); Try("carte", "", null, "chasse"); Try("carte", "", null, "efface"); Try("carte", "x", null, "inconnu");
        Console.WriteLine($"{count} requêtes en {watch.ElapsedMilliseconds} ms · {failures.Count} échec(s)");
        foreach (var failure in failures.Take(40)) Console.WriteLine("  " + failure);
        break;
    }
    case "tribe":
    {
        foreach (var r in catalog.Sheet<BeastReputationRank>().Take(12))
            Console.WriteLine($"rank row {r.RowId} {r.Name.ExtractText()} required={r.RequiredReputation}");
        var tribeId = uint.Parse(rest[0]);
        Console.WriteLine($"tribe {tribeId} {catalog.Sheet<BeastTribe>().GetRowOrDefault(tribeId)?.Name.ExtractText()}");
        foreach (var g in quests.Where(q => q.BeastTribe.RowId == tribeId).GroupBy(q => (q.BeastReputationRank.RowId, q.DailyQuestPool > 0, q.BeastReputationValue)).OrderBy(g => g.Key))
            Console.WriteLine($"  rank={g.Key.Item1} daily={g.Key.Item2} value={g.Key.Item3} count={g.Count()} ex={string.Join(" | ", g.Take(3).Select(q => $"{q.Name.ExtractText()} #{q.RowId} prev={string.Join(",", q.PreviousQuest.Select(p => p.RowId))}"))}");
        break;
    }
    case "unlocks":
    {
        foreach (var job in catalog.Sheet<ClassJob>().Where(j => j.RowId > 0))
        {
            var viaQuest = quests.Where(q => q.ClassJobUnlock.RowId == job.RowId).Select(q => $"{q.RowId}:{q.Id.ExtractText()}").ToArray();
            Console.WriteLine($"{job.RowId} {job.Abbreviation.ExtractText()} {job.Name.ExtractText()} parent={job.ClassJobParent.RowId} unlockQuest={job.UnlockQuest.RowId}:{quests.GetRowOrDefault(job.UnlockQuest.RowId)?.Id.ExtractText()} viaClassJobUnlock=[{string.Join(" ", viaQuest)}]");
        }
        break;
    }
    case "towns":
        foreach (var t in catalog.Sheet<Town>()) Console.WriteLine($"{t.RowId} {t.Name.ExtractText()}");
        break;
    case "icons":
        foreach (var group in quests.Where(q => q.RowId >= 65536 && q.Name.ExtractText().Length > 0).GroupBy(q => q.EventIconType.RowId).OrderBy(g => g.Key))
        {
            var icon = catalog.Sheet<EventIconType>().GetRowOrDefault(group.Key);
            Console.WriteLine($"type {group.Key}: map={icon?.MapIconAvailable} npc={icon?.NpcIconAvailable} count={group.Count()} ex: {string.Join(" | ", group.Take(3).Select(q => q.Name.ExtractText()))}");
        }
        break;
    case "unlockjob":
        foreach (var q in quests.Where(q => q.ClassJobUnlock.RowId == uint.Parse(rest[0]) || q.Id.ExtractText().Contains(rest.Length > 1 ? rest[1] : "\u0000")))
            Console.WriteLine($"{catalog.Graph.Display(q.RowId)} id={q.Id.ExtractText()} prev={string.Join(",", q.PreviousQuest.Select(p => p.RowId))} lvl={q.ClassJobLevel[0]} cat={q.ClassJobCategory0.RowId} icon={q.EventIconType.RowId} genre={q.JournalGenre.RowId} unlockJob={q.ClassJobUnlock.RowId}");
        break;
    case "idlike":
        foreach (var q in quests.Where(q => q.Id.ExtractText().Contains(rest[0])))
            Console.WriteLine($"{catalog.Graph.Display(q.RowId)} id={q.Id.ExtractText()} prev={string.Join(",", q.PreviousQuest.Select(p => p.RowId))} lock={string.Join(",", q.QuestLock.Select(p => p.RowId))} lvl={q.ClassJobLevel[0]} icon={q.EventIconType.RowId} genre={q.JournalGenre.RowId} unlockJob={q.ClassJobUnlock.RowId} start={catalog.StartingPoint(q)}");
        break;
    case "noms":
    {
        // Writes the static name index the plugin builds with `cache construire` (for terminal search tests).
        var names = StaticAtlas.Names(catalog, CancellationToken.None);
        File.WriteAllText(rest[0], System.Text.Json.JsonSerializer.Serialize(names, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        Console.WriteLine($"{names.Entries.Count} noms écrits dans {rest[0]}");
        break;
    }
    case "guide":
        var character = ProbeCharacter.Load(Environment.GetEnvironmentVariable("PROBE_CHAR"));
        var request = new GuideRequest(1, rest[0], rest.Length > 1 ? rest[1] : "", rest.Length > 2 ? rest[2] : null,
            rest.Length > 3 && rest[3].Length > 0 ? rest[3] : null, null, rest.Length > 4 ? rest[4] : null);
        var reply = new GuideFFXIVTerminal.Guide(catalog, character, new FakeMarket(), new FakeMap()).Run(request);
        if (Environment.GetEnvironmentVariable("PROBE_REPLY_JSON") is { Length: > 0 } replyFile)
        {
            File.WriteAllText(replyFile, System.Text.Json.JsonSerializer.Serialize(reply, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }));
            break;
        }
        Console.WriteLine(reply.Ok ? "[ok]" : "[erreur]");
        foreach (var line in reply.Lines) Console.WriteLine(line);
        if (reply.Data is not null)
            Console.WriteLine("[data] " + System.Text.Json.JsonSerializer.Serialize(reply.Data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        break;
}

static uint Crc(byte[] bytes)
{
    var c = 0xFFFFFFFFu;
    foreach (var b in bytes)
    {
        c ^= b;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
    }
    return c ^ 0xFFFFFFFFu;
}

static void WritePng(string path, int width, int height, byte[] rgba)
{
    using var file = File.Create(path);
    file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
    void Chunk(string type, byte[] body)
    {
        var len = BitConverter.GetBytes(body.Length); Array.Reverse(len); file.Write(len);
        var tb = System.Text.Encoding.ASCII.GetBytes(type); file.Write(tb); file.Write(body);
        var crc = Crc([.. tb, .. body]);
        var cb = BitConverter.GetBytes(crc); Array.Reverse(cb); file.Write(cb);
    }
    var ihdr = new byte[13];
    var wb = BitConverter.GetBytes(width); Array.Reverse(wb); wb.CopyTo(ihdr, 0);
    var hb = BitConverter.GetBytes(height); Array.Reverse(hb); hb.CopyTo(ihdr, 4);
    ihdr[8] = 8; ihdr[9] = 6;
    Chunk("IHDR", ihdr);
    using var raw = new MemoryStream();
    using (var z = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Optimal, true))
        for (var y = 0; y < height; y++) { z.WriteByte(0); z.Write(rgba, y * width * 4, width * 4); }
    Chunk("IDAT", raw.ToArray());
    Chunk("IEND", []);
}

sealed class FakeMap : IMapDisplay
{
    public string? Show(IReadOnlyList<MapPin> pins, string title)
    {
        Console.WriteLine($"[carte] {title}");
        foreach (var pin in pins) Console.WriteLine($"[carte]   terr={pin.TerritoryId} map={pin.MapId} world=({pin.World.X:F1},{pin.World.Y:F1}) r={pin.Radius} {pin.Label}");
        return null;
    }
    public string? Clear() { Console.WriteLine("[carte] effacée"); return null; }
}

sealed class FakeMarket : IMarket
{
    public IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> Prices(IReadOnlyCollection<uint> itemIds, uint worldId)
    {
        var path = Environment.GetEnvironmentVariable("PROBE_PRICES");
        if (path is null) return new Dictionary<(uint, bool), MarketPrice>();
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return UniversalisMarket.Parse(doc).Where(p => itemIds.Contains(p.Key.Item1)).ToDictionary(p => p.Key, p => p.Value);
    }
}

sealed class ProbeCharacter : ICharacter
{
    public bool IsReady { get; set; } = true;
    public uint TerritoryId { get; set; } = 132;
    public uint CurrentJobId { get; set; } = 19;
    public int CurrentJobLevel { get; set; } = 50;
    public uint? EquippedMainHandId { get; set; }
    public HashSet<uint> Aetherytes { get; set; } = [];
    public HashSet<uint> Currents { get; set; } = [];
    public HashSet<uint> Flying { get; set; } = [];
    public HashSet<uint> Done { get; set; } = [];
    public Dictionary<uint, byte> Active { get; set; } = [];
    public Dictionary<uint, int> Items { get; set; } = [];
    public Dictionary<uint, int> Jobs { get; set; } = [];
    public uint World { get; set; } = 33;
    public uint FirstClass { get; set; }
    public uint Town { get; set; }
    public uint FirstClassId => FirstClass;
    public uint StartTownId => Town;
    public List<HuntBill> Bills { get; set; } = [];
    public IReadOnlySet<uint> UnlockedAetherytes => Aetherytes;
    public IReadOnlySet<uint> AttunedCurrents => Currents;
    public IReadOnlySet<uint> FlyingZones => Flying;
    public byte? Sequence(uint questId) => Active.TryGetValue(questId, out var s) ? s : null;
    public bool Completed(uint questId) => Done.Contains(questId);
    public (int Rank, int Points)? Reputation(uint tribeId) => null;
    public int InventoryCount(uint itemId, bool hqOnly = false) => hqOnly ? 0 : Items.GetValueOrDefault(itemId);
    public int JobLevel(ClassJob job) => Jobs.GetValueOrDefault(job.RowId, 0);
    public bool? DutyUnlocked(ContentFinderCondition duty) => null;
    public bool? ItemUnlocked(Item item) => null;
    public uint HomeWorldId => World;
    public IReadOnlyList<InventoryStack> Stacks => Items.Select(p => new InventoryStack(p.Key, p.Value, false, "sacs")).ToArray();
    public IReadOnlyList<HuntBill> HuntBills => Bills;
    public static ProbeCharacter Load(string? path) => path is null ? new() :
        JsonSerializer.Deserialize<ProbeCharacter>(File.ReadAllText(path), new JsonSerializerOptions { IncludeFields = true })!;
}
