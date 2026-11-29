// Dispatches a terminal request to the right command and implements the quest,
// series, item and objective commands. Bigger commands live in their own *Guide class.

using Lumina.Excel.Sheets;
using System.Text.RegularExpressions;

namespace GuideFFXIVTerminal;

internal sealed class Guide(GameCatalog data, ICharacter character, IMarket? market = null, IMapDisplay? map = null,
    IActivityLog? activityLog = null, Func<DateTimeOffset>? clock = null, string? storage = null)
{
    /// <summary>Commands of the activity tracker.</summary>
    internal static readonly string[] ActivityModes = ["quotidien", "hebdo", "farm", "gils", "monnaies", "endgame", "reset", "priorites", "activite", "economie", "contenus"];

    private QuestGraph Graph => data.Graph;
    private readonly QuestAvailability availability = new(data, character);

    internal GuideReply Run(GuideRequest request)
    {
        Loc.Lang = Loc.Normalize(request.Langue);   // answers and game names in the terminal's language
        data.UseLanguage(Loc.GameLanguage);
        if (request.Version != 1 || request.Mode is null || request.Query is null ||
            request.Query.Length > 250 || request.Etherite?.Length > 250 || request.Mission?.Length > 250 ||
            request.Options?.Count > 16 || request.Options?.Any(option => option.Key.Length > 40 || option.Value is null || option.Value.Length > 250) == true ||
            (GuideModules.For(request.Mode) is null && request.Mode is not ("journal" or "zone" or "vol" or "vente" or "transfo" or "chasse" or "carte" or "perso" or "quotidien" or "hebdo"
                or "farm" or "gils" or "monnaies" or "endgame" or "reset" or "priorites" or "economie" or "contenus") && Normalize(request.Query).Length == 0))
            return GuideReply.Error("Requête illisible ou version du terminal incompatible.");
        if (!character.IsReady)
            return GuideReply.Error("Connecte ton personnage dans FFXIV avant de consulter sa progression.");
        if (GuideModules.For(request.Mode) is { } module)
            return module.Run(new ModuleContext(data, character, character.ModuleSnapshot, market, map,
                activityLog ?? new MemoryActivityLog(), clock?.Invoke() ?? DateTimeOffset.UtcNow, ResetClock.Zone(request.Fuseau), storage), request);

        return request.Mode switch
        {
            "journal" => Journal(),
            "zone" => new ZoneGuide(data, character, availability).Run(request),
            "vol" => new FlightGuide(data, character, availability).Run(request.Query),
            "quete" => WithQuest(request.Query, QuestSheet),
            "suite" => QuestSeries(request.Query),
            "objet" => FindItem(request.Query),
            "butin" => new LootGuide(data, character).Run(request),
            "objectif" => Objective(request.Query),
            "vente" => new TradeGuide(data, character, market).Sell(request.Minimum ?? 2000),
            "transfo" => new TradeGuide(data, character, market).Transform(request.Query),
            "chasse" => request.Flag("liste") ? new HuntGuide(data, character).Run() : HuntWithMap(),
            "perso" => Profile(request),
            "carte" => new MapGuide(data, character, map).Run(request.Cible ?? "", request.Query),
            "quotidien" or "hebdo" or "farm" or "endgame" or "reset" or "priorites" or "activite" or "contenus" => Activities(request).Run(request),
            "gils" => Economy(request, null).Gils(Activities(request)),
            "monnaies" => Economy(request, null).Currencies(Normalize(request.Query) == "toutes"),
            "economie" => Economy(request, market).Economy(request.Objectif),
            _ => GuideReply.Error("Commande inconnue.")
        };
    }

    /// <summary>`chasse`: lists the targets and also opens the game map on them, like `carte chasse`.</summary>
    private GuideReply HuntWithMap()
    {
        var reply = new HuntGuide(data, character).Run();
        if (!reply.Ok || character.HuntBills.Count == 0 || map is null)
            return reply;
        var shown = new MapGuide(data, character, map).Run("chasse", "");
        var lines = reply.Lines.Where(line => !line.StartsWith("Pour afficher les cibles restantes", StringComparison.Ordinal)).ToList();
        lines.Add(shown.Ok
            ? "Carte du jeu ouverte sur les cibles restantes (`carte efface` pour retirer les marqueurs)."
            : $"Carte du jeu non ouverte : {shown.Lines.FirstOrDefault() ?? "raison inconnue"}");
        return new GuideReply(true, lines)
        {
            Data = (reply.Data as HuntData ?? new HuntData([], null)) with { Carte = shown.Ok ? shown.Data as MapData : null },
        };
    }

    /// <summary>"Cerberus (Chaos, Europe)": world, its data center and the data center's region.</summary>
    private string WorldLabel(uint worldId)
    {
        if (data.Sheet<World>().GetRowOrDefault(worldId) is not { } world)
            return "inconnu";
        var center = data.Sheet<WorldDCGroupType>().GetRowOrDefault(world.DataCenter.RowId);
        var region = center?.Region.RowId switch { 1 => "Japon", 2 => "Amérique du Nord", 3 => "Europe", 4 => "Océanie", _ => null };
        // The sheets put some data centers together (Chaos and Light share one group): take the exact
        // split from Universalis when it answers, otherwise show only the region rather than a wrong name.
        string? dataCenter = null;
        try
        {
            dataCenter = (market as IMarketData)?.DataCenters().FirstOrDefault(known => known.Worlds.Contains(worldId))?.Name;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            dataCenter = null;
        }
        var details = string.Join(", ", new[] { dataCenter, region }.Where(text => !string.IsNullOrEmpty(text)));
        return details.Length > 0 ? $"{world.Name.ExtractText()} ({details})" : world.Name.ExtractText();
    }

    private ActivityGuide Activities(GuideRequest request) =>
        new(data, character, activityLog ?? new MemoryActivityLog(), clock?.Invoke() ?? DateTimeOffset.UtcNow, ResetClock.Zone(request.Fuseau));

    private EconomyGuide Economy(GuideRequest request, IMarket? prices) =>
        new(data, character, prices, clock?.Invoke() ?? DateTimeOffset.UtcNow, ResetClock.Zone(request.Fuseau));

    /// <summary>What the guide reads about the character: useful to understand a surprising status.</summary>
    private GuideReply Profile(GuideRequest request)
    {
        var jobs = data.Sheet<ClassJob>();
        List<string> lines =
        [
            $"Job actuel : {jobs.GetRowOrDefault(character.CurrentJobId)?.Name.ExtractText()} niveau {character.CurrentJobLevel} · zone : {data.Zone(character.TerritoryId)}.",
            $"Monde d’origine : {WorldLabel(character.HomeWorldId)}.",
            .. character.CurrentWorldId != 0 && character.CurrentWorldId != character.HomeWorldId
                ? new[] { $"Monde actuel : {WorldLabel(character.CurrentWorldId)} (voyage en cours)." } : [],
            .. character.ClientLanguage.Length > 0 || character.GameVersion.Length > 0
                ? new[] { $"Client du jeu : langue {character.ClientLanguage}{(character.GameVersion.Length > 0 ? $" · version {character.GameVersion}" : "")}." } : [],
            $"Extension la plus récente possédée : {(character.MaxExpansion >= 0 ? data.Sheet<ExVersion>().GetRowOrDefault((uint)character.MaxExpansion)?.Name.ExtractText() : "inconnue")}.",
            $"Grande Compagnie : {(character.GrandCompanyId is { } gc ? gc == 0 ? "aucune" : $"{data.Sheet<GrandCompany>().GetRowOrDefault(gc)?.Name.ExtractText()} (grade {character.GrandCompanyRank(gc)})" : "inconnue")}.",
        ];
        lines.AddRange(availability.DescribeStart());
        var levels = character.JobLevels.Where(entry => entry.Value > 0)
            .Select(entry => (Name: jobs.GetRowOrDefault(entry.Key)?.Name.ExtractText(), Level: entry.Value))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name)).OrderByDescending(entry => entry.Level).ToArray();
        if (levels.Length > 0)
            lines.Add($"Classes et jobs : {string.Join(" · ", levels.Select(entry => $"{entry.Name} {entry.Level}"))}.");
        var completed = data.Graph.Quests.Keys.Count(character.Completed);
        var active = data.Graph.Quests.Keys.Count(id => character.Sequence(id).HasValue);
        lines.Add($"Quêtes terminées lues : {completed} · en cours : {active}.");
        return new GuideReply(true, lines)
        {
            Data = request.Flag("identite") ? new
            {
                personnage = string.IsNullOrWhiteSpace(character.CharacterName) ? null : character.CharacterName,
                job = jobs.GetRowOrDefault(character.CurrentJobId)?.Name.ExtractText(),
                niveau = character.CurrentJobLevel,
                zone = data.Zone(character.TerritoryId),
                quetesTerminees = completed,
                quetesEnCours = active,
            } : null,
        };
    }

    private GuideReply Journal()
    {
        var active = Graph.Quests.Values.Where(row => character.Sequence(row.Id).HasValue).OrderBy(row => row.Name).ToArray();
        var rows = active.SelectMany(row => QuestDetails(row.Id).Lines.Append("")).ToArray();
        var entries = active.Select(row => JournalEntry(row.Id)).ToArray();
        return rows.Length == 0 ? new GuideReply(true, ["Aucune quête ordinaire en cours dans le journal."]) { Data = entries }
            : new GuideReply(true, rows) { Data = entries };
    }

    /// <summary>Structured journal row: current step, its objectives and the zone of the step when the sheet gives one.</summary>
    private object JournalEntry(uint id)
    {
        var row = data.Sheet<Quest>().GetRow(id);
        var step = character.Sequence(id) ?? 0;
        var zone = row.TodoParams.Where(entry => entry.ToDoCompleteSeq == step).SelectMany(entry => entry.ToDoLocation)
            .Where(location => location.RowId > 0).Select(location => location.ValueNullable).OfType<Level>()
            .Where(level => level.Territory.RowId > 0).Select(level => data.Zone(level.Territory.RowId))
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
        return new { id, nom = Graph.Name(id), etape = (int)step, objectifs = data.ActiveObjectives(row, step).ToArray(), zone };
    }

    private GuideReply QuestSeries(string query)
    {
        var groups = Matches(data.JournalGroups(Graph), group => group.Name, query)
            .GroupBy(group => group.Name, StringComparer.Ordinal).Select(group => (group.Key, group.SelectMany(x => x.Ids).Distinct().ToArray()))
            .ToArray();
        if (groups.Length > 0)
        {
            var ids = groups.SelectMany(group => group.Item2).Distinct();
            return Series(string.Join(" / ", groups.Select(group => group.Key)), Graph.Order(ids));
        }
        return WithQuest(query, id => Series(Graph.Name(id), Graph.Chain(id)));
    }

    private GuideReply Series(string title, IReadOnlyList<uint> ids)
    {
        var all = ids.Select(id => (Id: id, Step: character.Sequence(id), Done: character.Completed(id))).ToArray();
        // Variants closed by an earlier choice, or meant for another starting class or city, are not "remaining" quests.
        var excluded = all.Where(row => !row.Done && !row.Step.HasValue &&
            availability.Check(data.Sheet<Quest>().GetRow(row.Id)).Excluded).Select(row => row.Id).ToHashSet();
        var rows = all.Where(row => !excluded.Contains(row.Id)).ToArray();
        var finished = rows.Count(row => row.Done);
        var active = rows.Where(row => row.Step.HasValue).ToArray();
        var lines = new List<string> { title, $"{finished}/{rows.Length} terminées dans cette sélection." };
        if (finished > 0)
            lines.Add($"Dernière terminée dans l’ordre de la sélection : {Graph.Display(rows.Last(row => row.Done).Id)}.");
        foreach (var row in active)
            lines.AddRange(QuestDetails(row.Id).Lines);
        if (active.Length == 0 && finished < rows.Length)
        {
            var pending = rows.Where(row => !row.Done).ToArray();
            var next = pending.Where(row =>
            {
                var node = Graph.Quests[row.Id];
                return node.Previous.Length == 0 || (node.Any ? node.Previous.Any(character.Completed) : node.Previous.All(character.Completed));
            }).Select(row => (row.Id, Access: availability.Check(data.Sheet<Quest>().GetRow(row.Id))))
              .OrderBy(row => row.Access.Blockers.Length > 0)
              .ThenBy(row => row.Access.Unknowns.Length > 0).ToArray();
            if (next.Length == 0)
            {
                lines.Add("Première quête restante et ses prérequis :");
                lines.AddRange(QuestDetails(pending[0].Id).Lines);
            }
            else
            {
                lines.Add("Prochaines quêtes selon les conditions connues :");
                foreach (var row in next.Take(5))
                    lines.AddRange(QuestDetails(row.Id).Lines);
            }
        }
        var left = rows.Where(row => !row.Done && !row.Step.HasValue).ToArray();
        if (left.Length > 0)
        {
            lines.Add($"Restantes hors journal ({left.Length}) :");
            lines.AddRange(left.Select(row => $"  - {Graph.Display(row.Id)}"));
        }
        if (excluded.Count > 0)
            lines.Add($"Variantes écartées pour ce personnage (choix déjà fait ou autre départ) : {excluded.Count}. Détail : quete ID.");
        if (finished > 0)
        {
            lines.Add("Quêtes terminées :");
            lines.AddRange(rows.Where(row => row.Done).Select(row => $"  - {Graph.Display(row.Id)}"));
        }
        return new GuideReply(true, lines);
    }

    private GuideReply WithQuest(string query, Func<uint, GuideReply> found)
    {
        if (uint.TryParse(query.Trim().TrimStart('#'), out var id))
        {
            if (id is > 0 and < 65_536)
                id += 65_536;
            return Graph.Quests.ContainsKey(id) ? found(id) : GuideReply.Error($"Quête #{id} introuvable.");
        }
        var results = Matches(Graph.Quests.Values, row => row.Name, query).Take(12).ToArray();
        return results.Length switch
        {
            0 => GuideReply.Error($"Aucune quête trouvée pour « {query} ». Essaie son nom affiché dans le jeu."),
            1 => found(results[0].Id),
            _ => GuideReply.Error(["Plusieurs quêtes correspondent. Choisis un ID :", .. results.Select(row => $"  - {Graph.Display(row.Id)}")])
        };
    }

    private GuideReply QuestDetails(uint id)
    {
        var row = data.Sheet<Quest>().GetRow(id);
        var step = character.Sequence(id);
        var done = character.Completed(id);
        var access = step.HasValue || done ? null : availability.Check(row);
        var status = step.HasValue ? $"en cours (séquence {step})" : done ? "terminée" : access!.Status;
        var lines = new List<string> { $"{Graph.Display(id)} — {status}" };
        if (step is byte sequence)
        {
            var objectives = data.ActiveObjectives(row, sequence).ToArray();
            lines.AddRange(objectives.Length == 0
                ? ["  Objectif détaillé indisponible. Consulte ton journal en jeu."]
                : objectives.Select(objective => $"  Objectif du journal : {objective}"));
            lines.AddRange(QuestItems(id, alreadyStarted: true));
            return new GuideReply(true, lines);
        }
        if (done)
            return new GuideReply(true, lines);

        var level = row.ClassJobLevel[0];
        var jobs = row.ClassJobCategory0.ValueNullable?.Name.ExtractText();
        if (level > 0)
            lines.Add($"  Niveau requis : {level}{(string.IsNullOrWhiteSpace(jobs) ? "" : $" · {jobs}")}.");
        if (data.StartingPoint(row) is { } start)
            lines.Add($"  Départ : {start} · carte quete {id}");
        lines.AddRange(QuestItems(id, alreadyStarted: false));

        var requirements = Graph.Requirements(id, availability.Satisfied);
        if (requirements.Required.Count > 0)
        {
            lines.Add($"  Quêtes prérequises restantes ({requirements.Required.Count}, dans l’ordre) :");
            lines.AddRange(requirements.Required.Select(previous => $"    - {Graph.Display(previous)}"));
        }
        foreach (var options in requirements.Alternatives)
        {
            // Alternatives this character can no longer take (other start, class already unlocked) are hidden.
            var possible = options.Where(option => !availability.IsUnreachable(option)).ToArray();
            if (possible.Length > 0)
                lines.Add($"  Une de ces quêtes alternatives suffit : {string.Join(" / ", possible.Select(Graph.Display))}.");
        }
        lines.AddRange(RequiredItems(row));
        lines.AddRange(access!.Blockers.Select(reason => $"  Blocage : {reason}"));
        if (access.JobSwitch is { } jobHint)
            lines.Add($"  Job : {jobHint}");
        lines.AddRange(access.Unknowns.Select(reason => $"  À vérifier : {reason}"));
        var duties = row.InstanceContent.Where(content => content.RowId != 0)
            .Select(content => data.Sheet<ContentFinderCondition>().GetRowOrDefault(content.ValueNullable?.ContentFinderCondition.RowId ?? 0)?.Name.ExtractText())
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        if (duties.Length > 0)
            lines.Add($"  Activités prérequises : {string.Join(" / ", duties)}.");
        return new GuideReply(true, lines);
    }

    /// <summary>`quete`: the detail lines of <see cref="QuestDetails"/> plus the same information in structured form.</summary>
    private GuideReply QuestSheet(uint id) => QuestDetails(id) with { Data = QuestData(id) };

    private object QuestData(uint id)
    {
        var row = data.Sheet<Quest>().GetRow(id);
        var step = character.Sequence(id);
        var done = character.Completed(id);
        var access = step.HasValue || done ? null : availability.Check(row);
        var status = step.HasValue ? $"en cours (séquence {step})" : done ? "terminée" : access!.Status;
        var objectives = step is byte sequence ? data.ActiveObjectives(row, sequence).ToArray() : [];
        var items = new List<object>();
        if (!done)
        {
            foreach (var (item, name) in data.Supplemental.RequiredItems(id)
                .Select(entry => (Entry: entry, Name: data.Sheet<Item>().GetRowOrDefault(entry.Id)?.Name.ExtractText()))
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Name)))
                items.Add(new { id = item.Id, nom = name + (item.Hq ? " HQ" : ""), quantite = (int?)item.Quantity, possede = character.InventoryCount(item.Id, item.Hq) });
            if (!step.HasValue)
                foreach (var wanted in data.QuestScriptItems(row))
                    if (data.Sheet<Item>().GetRowOrDefault(wanted)?.Name.ExtractText() is { Length: > 0 } name && !string.IsNullOrWhiteSpace(name))
                        items.Add(new { id = wanted, nom = name, quantite = (int?)null, possede = OwnedCount(wanted) });
        }
        object? start = null;
        var requirements = new List<object>();
        var alternatives = new List<object[]>();
        if (!step.HasValue && !done)
        {
            if (data.StartingPoint(row) is not null)
            {
                var level = row.IssuerLocation.ValueNullable;
                var (x, y) = StructuredPoints.At(data, level);
                var teleports = level is { Territory.RowId: > 0 } ? data.Zones.TeleportsFor(level.Value.Territory.RowId).ToArray() : [];
                start = new
                {
                    pnj = data.Sheet<ENpcResident>().GetRowOrDefault(row.IssuerStart.RowId)?.Singular.ExtractText() is { Length: > 0 } npc ? npc : null,
                    zone = level is { Territory.RowId: > 0 } ? data.Zone(level.Value.Territory.RowId) : null,
                    x,
                    y,
                    etherite = ZoneIndex.Nearest(level, teleports)?.Name,
                    etheriteSecondaire = QuestPlaces.For(data).SecondaryAetheryte(level),
                };
            }
            var route = Graph.Requirements(id, availability.Satisfied);
            foreach (var previous in route.Required)
                requirements.Add(new { id = previous, nom = Graph.Name(previous), etat = PrerequisiteState(previous) });
            foreach (var options in route.Alternatives)
            {
                var possible = options.Where(option => !availability.IsUnreachable(option)).ToArray();
                if (possible.Length > 0)
                    alternatives.Add(possible.Select(option => (object)new { id = option, nom = Graph.Name(option), etat = PrerequisiteState(option) }).ToArray());
            }
        }
        var enrichment = QuestEnrichment.For(data);
        var (type, genre, category) = enrichment.Kind(row);
        var followers = enrichment.Followers(id);
        return new
        {
            id,
            nom = Graph.Name(id),
            etat = status,
            niveau = row.ClassJobLevel[0] > 0 ? (int?)row.ClassJobLevel[0] : null,
            extension = data.Sheet<ExVersion>().GetRowOrDefault(row.Expansion.RowId)?.Name.ExtractText(),
            depart = start,
            prerequis = requirements,
            alternatives,
            objets = items,
            objectifs = objectives,
            blocages = access?.Blockers ?? [],
            aVerifier = access?.Unknowns ?? [],
            type,
            genre,
            categorie = category,
            destination = enrichment.Destination(row),
            recompenses = enrichment.Rewards(row),
            gils = row.GilReward > 0 ? (int?)row.GilReward : null,
            experienceFacteur = row.ExpFactor > 0 ? (int?)row.ExpFactor : null,
            suite = followers.Take(QuestEnrichment.MaxFollowers).Select(next => new { id = next, nom = Graph.Name(next), etat = PrerequisiteState(next) }).ToArray(),
            suiteTotal = followers.Count,
            debloque = enrichment.Unlocks(row).ToArray(),
            principaleNonTerminee = type == "principale" && !done,
        };
    }

    private string PrerequisiteState(uint id) =>
        character.Completed(id) ? "terminée" : character.Sequence(id).HasValue ? "en cours" : availability.Check(data.Sheet<Quest>().GetRow(id)).Status;

    /// <summary>
    /// Items the quest script asks the player to bring (RITEM parameters), e.g. the base weapon of a
    /// relic quest, with how many the character owns anywhere (bags, armoury, saddlebag, equipped).
    /// </summary>
    private IEnumerable<string> RequiredItems(Quest quest)
    {
        var wanted = data.QuestScriptItems(quest).ToArray();
        if (wanted.Length == 0)
            yield break;
        var items = data.Sheet<Item>();
        var parts = wanted.Select(id => (Id: id, Name: items.GetRowOrDefault(id)?.Name.ExtractText()))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .Select(entry => $"{entry.Name} [#{entry.Id}] · possédé {OwnedCount(entry.Id)}").ToArray();
        if (parts.Length > 0)
            yield return $"  Objets demandés au cours de la quête : {string.Join(" · ", parts)}.";
    }

    private int OwnedCount(uint itemId) =>
        Math.Max(character.InventoryCount(itemId), character.Stacks.Where(stack => stack.ItemId == itemId).Sum(stack => stack.Quantity))
        + character.EquippedItems.Count(id => id == itemId);

    private IEnumerable<string> QuestItems(uint questId, bool alreadyStarted)
    {
        var items = data.Supplemental.RequiredItems(questId)
            .Select(entry => (Entry: entry, Name: data.Sheet<Item>().GetRowOrDefault(entry.Id)?.Name.ExtractText()))
            .Where(row => !string.IsNullOrWhiteSpace(row.Name)).ToArray();
        if (items.Length == 0)
            yield break;
        yield return "  Objets répertoriés sur l’ensemble de la quête (Allagan Tools) :";
        foreach (var (item, name) in items)
        {
            var owned = character.InventoryCount(item.Id, item.Hq);
            var missing = alreadyStarted ? "" : $" · manque {Math.Max(0, item.Quantity - owned)}";
            yield return $"    - {name}{(item.Hq ? " HQ" : "")} [#{item.Id}] ×{item.Quantity} · inventaire {owned}{missing}";
        }
    }

    private GuideReply FindItem(string query)
    {
        var sheet = data.Sheet<Item>();
        var items = uint.TryParse(query.Trim().TrimStart('#'), out var id)
            ? sheet.Where(item => item.RowId == id && item.RowId > 0).ToArray()
            : Matches(sheet.Where(item => item.RowId > 0), item => item.Name.ExtractText(), query).Take(12).ToArray();
        return items.Length switch
        {
            0 => GuideReply.Error($"Aucun objet trouvé pour « {query} »."),
            1 => new GuideReply(true, ItemDetails(items[0]).ToList()) { Data = ItemData(items[0]) },
            _ => GuideReply.Error(["Plusieurs objets correspondent. Choisis un ID :", .. items.Select(item => $"  - {item.Name.ExtractText()} [#{item.RowId}]")])
        };
    }

    private object ItemData(Item item)
    {
        var id = item.RowId;
        var breakdown = InventaireModule.Breakdown(data, character, storage, clock?.Invoke() ?? DateTimeOffset.UtcNow, id).ToArray();
        var sources = data.ItemSources(item).Select(text => new { type = SourceType(text), texte = text }).ToList();
        foreach (var recipe in data.Crafts.ByResult[id].Take(5))
        {
            var type = data.Sheet<CraftType>().GetRowOrDefault(recipe.CraftType.RowId)?.Name.ExtractText();
            var level = recipe.RecipeLevelTable.ValueNullable?.ClassJobLevel;
            sources.Add(new { type = "artisanat", texte = $"Recette : {type} niv. {level} · produit {recipe.AmountResult}." });
        }
        double? price = data.Sources.SoldByVendor(id) && item.PriceMid > 0 ? item.PriceMid : null;
        var vendors = data.Vendors(id).Select(pin => StructuredPoints.Point(data, pin)).DistinctBy(point => (point.Nom, point.Zone, point.X, point.Y)).Take(10)
            .Select(point => new
            {
                pnj = point.Nom.StartsWith("Vendeur ", StringComparison.Ordinal) ? point.Nom["Vendeur ".Length..] : point.Nom,
                zone = point.Zone,
                x = point.X,
                y = point.Y,
                prix = price,
            }).ToArray();
        var quests = data.Sources.QuestRewards[id].Take(10)
            .Where(quest => data.Sheet<Quest>().GetRowOrDefault(quest)?.Name.ExtractText() is { Length: > 0 })
            .Select(quest => new { id = quest, nom = data.Sheet<Quest>().GetRow(quest).Name.ExtractText() }).ToArray();
        var fiche = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["nom"] = item.Name.ExtractText(),
            ["inventaire"] = character.InventoryCount(id),
            ["repartition"] = breakdown.Length == 0 ? null : string.Join(" ", breakdown),
            ["sources"] = sources,
            ["vendeurs"] = vendors,
            ["quetes"] = quests,
        };
        // Relations (rarity, stats, recipes, shop exchanges and upgrades): see Plugin/Modules/Objets.
        foreach (var field in new ItemRelations(data, character).Facts(item))
            fiche[field.Key] = field.Value;
        return fiche;
    }

    internal static string SourceType(string text) => text switch
    {
        _ when text.StartsWith("Échangeable", StringComparison.Ordinal) => "marché",
        _ when text.StartsWith("Vendeur", StringComparison.Ordinal) || text.StartsWith("Vendu en boutique", StringComparison.Ordinal) => "vendeur",
        _ when text.StartsWith("Récolte", StringComparison.Ordinal) => "récolte",
        _ when text.StartsWith("Pêche", StringComparison.Ordinal) || text.Contains("points de pêche", StringComparison.Ordinal) => "pêche",
        _ when text.StartsWith("Récompense de quête", StringComparison.Ordinal) => "quête",
        _ when text.StartsWith("Butin", StringComparison.Ordinal) || text.StartsWith("ALÉA", StringComparison.Ordinal)
            || text.Contains("sources d’instance", StringComparison.Ordinal) || text.Contains("sources de monstres", StringComparison.Ordinal)
            || text.Contains(" autres ALÉA ", StringComparison.Ordinal) => "butin",
        _ when text.StartsWith("Échange", StringComparison.Ordinal) => "échange",
        _ when text.StartsWith("Recette", StringComparison.Ordinal) => "artisanat",
        _ => "autre",
    };

    private IEnumerable<string> ItemDetails(Item item)
    {
        yield return $"{item.Name.ExtractText()} [#{item.RowId}]";
        yield return $"Inventaire du personnage : {character.InventoryCount(item.RowId)}.";
        foreach (var line in InventaireModule.Breakdown(data, character, storage, clock?.Invoke() ?? DateTimeOffset.UtcNow, item.RowId))
            yield return line;
        if (character.ItemUnlocked(item) is bool unlocked)
            yield return unlocked ? "Récompense déjà enregistrée." : "Récompense à enregistrer.";
        var sources = data.ItemSources(item).ToArray();
        foreach (var source in sources)
            yield return source;

        var recipes = data.Crafts.ByResult[item.RowId].Take(6).ToArray();
        foreach (var recipe in recipes.Take(5))
        {
            var type = data.Sheet<CraftType>().GetRowOrDefault(recipe.CraftType.RowId)?.Name.ExtractText();
            var level = recipe.RecipeLevelTable.ValueNullable?.ClassJobLevel;
            yield return $"Recette : {type} niv. {level} · produit {recipe.AmountResult}.";
            var ingredients = recipe.Ingredient.Select((reference, slot) => (Id: reference.RowId, Qty: recipe.AmountIngredient[slot]))
                .Where(row => row.Id != 0 && row.Qty > 0).GroupBy(row => row.Id);
            foreach (var ingredient in ingredients)
            {
                var owned = character.InventoryCount(ingredient.Key);
                var amount = ingredient.Sum(row => row.Qty);
                var name = data.Sheet<Item>().GetRowOrDefault(ingredient.Key)?.Name.ExtractText();
                yield return $"  - {name} [#{ingredient.Key}] ×{amount} · inventaire {owned} · manque {Math.Max(0, amount - owned)}";
            }
        }
        if (recipes.Length > 5)
            yield return "Autres recettes disponibles dans le carnet d’artisanat.";
        if (recipes.Length == 0 && sources.All(source => source.StartsWith("Échangeable", StringComparison.Ordinal)))
            yield return "Source d’origine inconnue dans le catalogue local. Les tables de butin ne sont pas toutes exposées par le jeu.";
        if (sources.Any(source => source.StartsWith("Récolte", StringComparison.Ordinal) || source.StartsWith("Pêche", StringComparison.Ordinal) ||
                source.StartsWith("Vendeur", StringComparison.Ordinal)))
            yield return $"Sur la carte du jeu : carte objet {item.RowId}";
    }

    private GuideReply Objective(string query)
    {
        var key = Normalize(query);
        if (key is "epopee" or "msq")
            return QuestSeries("épopée");
        if (key.Contains("tresor", StringComparison.Ordinal) && (key.Contains("carte", StringComparison.Ordinal) || key.Contains("chasse", StringComparison.Ordinal)))
        {
            var digits = Regex.Matches(key, "[0-9]+").Select(match => match.Value).ToArray();
            if (digits.Length == 0 || digits.SequenceEqual(["70"]))
                return Treasure(digits.Length > 0);
        }

        var duties = Matches(data.Sheet<ContentFinderCondition>(), row => row.Name.ExtractText(), query).Take(60).ToArray();
        if (duties.Length > 1 && DutySeries(duties) is { } series)
            return series;
        if (duties.Length > 1)
            return GuideReply.Error(["Plusieurs activités correspondent. Précise le nom :", .. duties.Take(12).Select(duty => $"  - {duty.Name.ExtractText()}")]);
        if (duties.Length == 1)
        {
            var duty = duties[0];
            var unlocked = character.DutyUnlocked(duty);
            var label = unlocked switch { true => "débloqué", false => "à débloquer", _ => "état inconnu" };
            var lines = new List<string> { $"{duty.Name.ExtractText()} — {label}" };
            if (duty.ClassJobLevelRequired > 0)
                lines.Add($"Niveau requis : {duty.ClassJobLevelRequired}. Niveau d’objet requis : {(duty.ItemLevelRequired == 0 ? "—" : duty.ItemLevelRequired)}.");
            if (unlocked == true)
                return new GuideReply(true, lines);

            var questIds = new[] { duty.UnlockCriteria, duty.UnlockCriteria2 }
                .Where(reference => reference.Is<Quest>() && Graph.Quests.ContainsKey(reference.RowId)).Select(reference => reference.RowId);
            var content = duty.Content.GetValueOrDefault<InstanceContent>();
            if (content is { RowId: > 0 } instance)
                questIds = questIds.Concat(data.Sheet<Quest>().Where(row => row.InstanceContentUnlock.RowId == instance.RowId && Graph.Quests.ContainsKey(row.RowId)).Select(row => row.RowId));
            var matchingQuests = questIds.Distinct().ToArray();
            foreach (var id in matchingQuests)
                lines.AddRange(QuestDetails(id).Lines);
            if (matchingQuests.Length == 0)
                lines.Add("Le catalogue local ne relie pas cette activité à une quête précise.");
            return new GuideReply(true, lines);
        }

        const uint mountAction = 1322;
        const uint minionAction = 853;
        var collectibleName = key.StartsWith("monture ", StringComparison.Ordinal) || key.StartsWith("mascotte ", StringComparison.Ordinal)
            ? key[(key.IndexOf(' ') + 1)..] : key;
        var mounts = data.Sheet<Mount>().Where(row => row.RowId > 0 && Normalize(row.Singular.ExtractText()) == collectibleName)
            .Select(row => (Kind: "Monture", Id: row.RowId, Name: row.Singular.ExtractText(), Action: mountAction));
        var minions = data.Sheet<Companion>().Where(row => row.RowId > 0 && Normalize(row.Singular.ExtractText()) == collectibleName)
            .Select(row => (Kind: "Mascotte", Id: row.RowId, Name: row.Singular.ExtractText(), Action: minionAction));
        var collectible = mounts.Concat(minions).Where(row =>
            (key.StartsWith("monture ", StringComparison.Ordinal) ? row.Action == mountAction : true) &&
            (key.StartsWith("mascotte ", StringComparison.Ordinal) ? row.Action == minionAction : true)).ToArray();
        if (collectible.Length > 0)
        {
            var lines = new List<string>();
            foreach (var entry in collectible)
            {
                lines.Add($"{entry.Kind} : {entry.Name}.");
                var items = data.Sheet<Item>().Where(row => row.ItemAction.RowId > 0 &&
                    row.ItemAction.ValueNullable is { } action && action.Action.RowId == entry.Action &&
                    action.Data[0] == entry.Id && row.Name.ExtractText().Length > 0).Take(5).ToArray();
                foreach (var item in items)
                    lines.AddRange(ItemDetails(item));
                if (items.Length == 0)
                    lines.Add("Objet de déblocage inconnu dans le catalogue local.");
            }
            return new GuideReply(true, lines);
        }

        var jobs = data.Sheet<ClassJob>().Where(row => row.RowId > 0 && Normalize(row.Name.ExtractText()) == key).Take(2).ToArray();
        if (jobs.Length == 1)
        {
            var job = jobs[0];
            var level = character.JobLevel(job);
            if (level > 0)
                return GuideReply.Output($"{job.Name.ExtractText()} — débloqué, niveau {level}.");
            if (Graph.Quests.ContainsKey(job.UnlockQuest.RowId))
                return QuestDetails(job.UnlockQuest.RowId);
            return GuideReply.Output($"{job.Name.ExtractText()} — non débloqué. Quête de déblocage inconnue dans les données locales.");
        }
        var quests = Matches(Graph.Quests.Values, row => row.Name, query).Take(2).ToArray();
        if (quests.Length == 1)
            return QuestDetails(quests[0].Id);
        return FindItem(query);
    }

    /// <summary>
    /// Several duties of one series (deep dungeon floors, Eureka zones…): one line per duty with its
    /// unlock state, in game order, then how to unlock the first one still locked.
    /// </summary>
    private GuideReply? DutySeries(ContentFinderCondition[] duties)
    {
        static string Series(ContentFinderCondition duty) => duty.Name.ExtractText().Split('(')[0].Trim();
        var name = Series(duties[0]);
        if (name.Length == 0 || duties.Any(duty => Series(duty) != name))
            return null;
        var ordered = duties.OrderBy(duty => duty.SortKey).ThenBy(duty => duty.RowId).ToArray();
        var states = ordered.Select(duty => (Duty: duty, Unlocked: character.DutyUnlocked(duty))).ToArray();
        var lines = new List<string>
        {
            $"{name} — {states.Count(state => state.Unlocked == true)}/{states.Length} étapes débloquées.",
        };
        lines.AddRange(states.Select(state =>
            $"  - {state.Duty.Name.ExtractText()} · {(state.Unlocked switch { true => "débloqué", false => "à débloquer", _ => "état inconnu" })}" +
            (state.Duty.ClassJobLevelRequired > 0 ? $" · niv. {state.Duty.ClassJobLevelRequired}" : "")));
        if (states.FirstOrDefault(state => state.Unlocked == false) is { Duty.RowId: > 0 } next)
        {
            var previous = states.TakeWhile(state => state.Duty.RowId != next.Duty.RowId).LastOrDefault();
            lines.Add(previous.Duty.RowId > 0
                ? $"Prochaine étape : termine {previous.Duty.Name.ExtractText()} pour débloquer {next.Duty.Name.ExtractText()}."
                : $"Prochaine étape : débloquer {next.Duty.Name.ExtractText()}.");
            var unlockQuests = new[] { next.Duty.UnlockCriteria, next.Duty.UnlockCriteria2 }
                .Where(reference => reference.Is<Quest>() && Graph.Quests.ContainsKey(reference.RowId)).Select(reference => reference.RowId).Distinct();
            foreach (var quest in unlockQuests)
                lines.AddRange(QuestDetails(quest).Lines);
        }
        return new GuideReply(true, lines);
    }

    private GuideReply Treasure(bool level70)
    {
        const uint unlock = 66747;
        var lines = new List<string> { level70 ? "Cartes au trésor niveau 70 · Stormblood" : "Chasse aux trésors" };
        var ready = character.Completed(unlock);
        if (ready)
            lines.Add("Déchiffrage et Excavation : acquis.");
        else
            lines.AddRange(QuestDetails(unlock).Lines);

        if (level70)
        {
            foreach (var (id, description) in new[] { (17835u, "solo"), (17836u, "groupe · chance de portail vers Uznair") })
            {
                var item = data.Sheet<Item>().GetRow(id);
                lines.Add($"{item.Name.ExtractText()} [#{id}] · {description} · inventaire {character.InventoryCount(id)}.");
            }

            var gathered = data.Sheet<ClassJob>().Where(job => job.Abbreviation.ExtractText() is "MIN" or "BTN" or "BOT")
                .Select(job => $"{job.Name.ExtractText()} {character.JobLevel(job)}").ToArray();
            if (gathered.Length > 0)
                lines.Add($"Tes niveaux : {string.Join(" · ", gathered)}.");
            lines.Add("Obtiens une carte au tableau des ventes ou sur un point de récolte niv. 70 dans Stormblood.");
            lines.Add("Exemple aux Lacs, près de Porta Praetoria : mineur X 11,4 · Y 16,6 ou botaniste X 28,4 · Y 9,8.");
            if (ready && (character.InventoryCount(17835) > 0 || character.InventoryCount(17836) > 0))
                lines.Add("Prochaine action : utilise Déchiffrage sur une carte de ton inventaire.");
            else if (ready)
                lines.Add("Prochaine action : procure-toi la vieille carte choisie.");
        }
        lines.Add("Après déchiffrage, rejoins le lieu dessiné et utilise Excavation.");
        return new GuideReply(true, lines);
    }

    private static string Normalize(string query) => QuestGraph.Normalize(query);

    internal static IEnumerable<T> Matches<T>(IEnumerable<T> rows, Func<T, string> name, string query)
    {
        var key = Normalize(query);
        var ordered = rows.Select(row => (Row: row, Name: name(row)))
            .Select(row => (row.Row, row.Name, Key: Normalize(row.Name)))
            .Where(row => row.Key.Contains(key, StringComparison.Ordinal))
            .OrderBy(row => row.Key != key).ThenBy(row => !row.Key.StartsWith(key, StringComparison.Ordinal))
            .ThenBy(row => row.Name.Length).ThenBy(row => row.Name, StringComparer.Ordinal)
            .ToArray();
        return (ordered.FirstOrDefault().Key == key ? ordered.Where(row => row.Key == key) : ordered).Select(row => row.Row);
    }
}
