// Tests of `collection` with simulated unlock snapshots, against the real French game sheets.

using GuideFFXIVTerminal;

internal static class CollectionsModuleTests
{
    private static readonly Dictionary<string, string> NoOptions = [];

    internal static void Run(GameCatalog catalog)
    {
        var kinds = CollectionCatalog.For(catalog).Kinds;
        var mounts = kinds.Single(kind => kind.Key == "montures");
        var minions = kinds.Single(kind => kind.Key == "mini-familiers");
        Expect.That(kinds.Count == 14, "quatorze collections (dont titres et parties de portrait) : " + kinds.Count);
        var titles = kinds.Single(kind => kind.Key == "titres");
        Expect.That(titles.Entries.Count > 500 && titles.Entries.Any(entry => entry.Name.Contains(" / ")), $"titres : {titles.Entries.Count}, formes masculine / féminine");
        foreach (var key in new[] { "cadres", "fonds", "decorations" })
            Expect.That(kinds.Single(kind => kind.Key == key).Entries.Count > 10, $"{key} : parties de portrait à débloquer");
        var titled = titles.Entries.First(entry => CollectionCatalog.For(catalog).TitleAchievements[entry.Id].Any());
        var titleReply = Expect.Run(catalog, new TestCharacter { ModuleData = new CollectionSnapshot(new Dictionary<string, IReadOnlySet<uint>> { ["titres"] = new HashSet<uint>() }) },
            "collection", "titres", Opt("manquants"));
        Expect.That(Expect.Text(titleReply).Contains("récompense du haut fait"), "un titre manquant dit de quel haut fait il vient : " + titleReply.Lines[0]);

        // Read in parts (one per frame): every entry is covered exactly once, parts are small, and one unreadable
        // part makes its whole collection "non lu" instead of a partial count.
        var stepped = (ISteppedReader)GuideModules.For("collection")!;
        var steps = stepped.Steps(catalog, new GuideRequest(1, "collection", ""));
        var expectedSteps = kinds.Sum(kind => (kind.Entries.Count + 249) / 250);
        Expect.That(steps.Count == expectedSteps, $"une étape par tranche de 250 : {steps.Count} au lieu de {expectedSteps}");
        var parts = new List<object?> { ("montures", new HashSet<uint> { 1, 2 }), ("montures", new HashSet<uint> { 3 }),
                                         ("emotes", (HashSet<uint>?)null), ("emotes", new HashSet<uint> { 9 }) };
        var merged = (CollectionSnapshot)stepped.Combine(parts)!;
        Expect.That(merged.Unlocked["montures"].Count == 3 && !merged.Unlocked.ContainsKey("emotes"),
            "les tranches se cumulent ; une tranche illisible rend la collection non lue");
        Expect.That(kinds.All(kind => kind.Entries.Count > 0 && kind.Entries.All(entry => entry.Name.Length > 0)), "aucun élément sans nom dans les totaux");
        Expect.That(mounts.Entries.Count > 200 && mounts.Excluded >= 0, "montures obtenables : " + mounts.Entries.Count);
        // Item -> element links, checked on real items.
        var chocobo = mounts.Entries.Single(entry => entry.Id == 1);
        Expect.That(chocobo.Items.Any(item => CollectionCatalog.For(catalog).ItemName(item) == "Sifflet chocobo"), "Sifflet chocobo débloque la monture 1");
        Expect.That(kinds.Single(kind => kind.Key == "coiffures").Entries.Any(entry => entry.Name == "Boucles" && entry.Items.Length > 0), "coiffure Boucles liée à son objet");
        Expect.That(kinds.Single(kind => kind.Key == "cartes").Entries.Any(entry => entry.Name == "dodo" && entry.Items.Length > 0), "carte dodo liée à son objet");

        // Simulated snapshot: first 100 mounts, all minions but 2, nothing else read.
        var ownedMounts = mounts.Entries.Take(100).Select(entry => entry.Id).ToHashSet();
        var ownedMinions = minions.Entries.Skip(2).Select(entry => entry.Id).ToHashSet();
        var snapshot = new CollectionSnapshot(new Dictionary<string, IReadOnlySet<uint>> { ["montures"] = ownedMounts, ["mini-familiers"] = ownedMinions });
        var character = new TestCharacter { ModuleData = snapshot };

        var summary = Expect.Run(catalog, character, "collection");
        var done = ownedMounts.Count + ownedMinions.Count;
        var total = mounts.Entries.Count + minions.Entries.Count;
        Expect.That(summary.Ok && summary.Lines[0].Contains($"{done}/{total}") && summary.Lines[0].Contains(CollectionsText.Percent(done, total)) && summary.Lines[0].Contains("détecté"),
            "total et % de la synthèse : " + Expect.Text(summary));
        Expect.That(summary.Lines.Any(line => line.Contains("Émotes : non lu")), "une collection non lue est dite non lue");
        Expect.That(summary.Lines.Any(line => line.Contains("obtenables") && line.Contains("exclus")), "la synthèse dit ce qui est exclu des totaux");
        Expect.That(summary.Data is not null, "JSON de la synthèse");

        var typed = Expect.Run(catalog, character, "collection", "montures");
        Expect.That(typed.Lines[0].StartsWith($"Montures — 100/{mounts.Entries.Count}") && typed.Lines.Any(line => line.StartsWith("Manquants :")), "détail d’une collection : " + Expect.Text(typed));
        Expect.That(Expect.Run(catalog, character, "collection", "mini familiers").Lines[0].StartsWith("Mini-familiers — " + ownedMinions.Count), "type avec variante sans accent ni tiret");

        var missing = Expect.Run(catalog, character, "collection", "montures", Opt("manquants"));
        var firstOwned = mounts.Entries[0].Name;
        Expect.That(missing.Lines.Count <= 32 && !missing.Lines.Any(line => line.Contains($"- {firstOwned} ")), "--manquants n’affiche pas les montures possédées : " + Expect.Text(missing));
        Expect.That(missing.Lines.Any(line => line.Contains("autres")), "liste plafonnée avec la suite");
        var missingData = Json(missing, "manquants");
        Expect.That(missingData.Count == mounts.Entries.Count - 100, "le JSON liste tous les manquants");
        Expect.That(missingData.All(row => row.Difficulty is "garanti à l’achat" or "récompense garantie" or "dépend de la chance" or "inconnue"), "difficultés connues");

        var safe = Expect.Run(catalog, character, "collection", "montures", Opt("manquants", "sans-chance"));
        var safeData = Json(safe, "manquants");
        Expect.That(safeData.Count > 0 && safeData.Count < missingData.Count && safeData.All(row => row.Difficulty is "garanti à l’achat" or "récompense garantie")
            && !safe.Lines.Any(line => line.Contains("dépend de la chance (")), "--sans-chance : aucun butin aléatoire : " + Expect.Text(safe));
        var easy = Json(Expect.Run(catalog, character, "collection", "montures", Opt("facile")), "manquants");
        Expect.That(easy.Count > 0 && easy.All(row => row.Easy), "--facile : achat direct ou quête accessible seulement");
        var solo = Expect.Run(catalog, character, "collection", "montures", Opt("solo"));
        var soloData = Json(solo, "manquants");
        Expect.That(soloData.Count > 0 && soloData.Count < missingData.Count && solo.Lines.Any(line => line.Contains("Filtre solo")),
            $"--solo : un sous-ensemble des manquants ({soloData.Count}/{missingData.Count}), filtre expliqué");
        Expect.That(!solo.Lines.Any(line => line.Contains(": échange ") || line.Contains("haut fait")), "--solo : aucune source d’échange ou de haut fait affichée : " + Expect.Text(solo));
        var obtained = Expect.Run(catalog, character, "collection", "montures", Opt("obtenus"));
        Expect.That(Json(obtained, "manquants").Count == 100 && obtained.Lines.Any(line => line.StartsWith("Obtenus : 100")),
            "--obtenus : les 100 montures possédées : " + string.Join(" | ", obtained.Lines.Take(3)));
        Expect.That(!Expect.Run(catalog, new TestCharacter(), "collection", "montures", Opt("obtenus")).Ok, "--obtenus sans lecture : erreur claire");

        // Search by name across every collection.
        var search = Expect.Run(catalog, character, "collection", "sifflet chocobo");
        var searchByName = Expect.Run(catalog, character, "collection", mounts.Entries[150].Name);
        Expect.That(searchByName.Ok && searchByName.Lines.Any(line => line.Contains(mounts.Entries[150].Name)), "recherche par nom d’élément : " + Expect.Text(searchByName));
        Expect.That(search.Ok && search.Lines[0].Contains("correspond"), "la recherche trouve aussi par nom d’objet de déblocage : " + Expect.Text(search));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Expect.Run(catalog, character, "collection", "mini-familiers", Opt("manquants"));
        Expect.That(timer.ElapsedMilliseconds < 1500, $"rapide après le premier appel : {timer.ElapsedMilliseconds} ms");
        Expect.That(!Expect.Run(catalog, character, "collection", "zzzqqq").Ok, "recherche sans résultat = erreur claire");

        // Not read at all.
        var unread = Expect.Run(catalog, new TestCharacter(), "collection");
        Expect.That(unread.Lines[0].Contains("non lu"), "sans lecture : non lu : " + Expect.Text(unread));
        var unreadType = Expect.Run(catalog, new TestCharacter(), "collection", "montures", Opt("manquants"));
        Expect.That(unreadType.Lines[0].Contains("non lu") && unreadType.Lines.Any(line => line.Contains("Impossible de dire ce qui manque")), "type non lu : " + Expect.Text(unreadType));

        // Full collection.
        var complete = new TestCharacter { ModuleData = new CollectionSnapshot(new Dictionary<string, IReadOnlySet<uint>> { ["montures"] = mounts.Entries.Select(entry => entry.Id).ToHashSet() }) };
        var full = Expect.Run(catalog, complete, "collection", "montures", Opt("manquants"));
        Expect.That(full.Lines.Any(line => line.Contains("collection complète")) && full.Lines[0].Contains("(100 %)"), "collection complète : " + Expect.Text(full));

        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
            foreach (var reply in new[] { summary, typed, missing, safe, search })
                Console.WriteLine(Expect.Text(reply).Replace(" | ", Environment.NewLine));
        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
        {
            var none = new TestCharacter { ModuleData = new CollectionSnapshot(kinds.ToDictionary(kind => kind.Key, kind => (IReadOnlySet<uint>)new HashSet<uint>())) };
            foreach (var type in new[] { "emotes", "coiffures", "cartes", "orchestrions", "lunettes", "bardes", "souvenirs", "accessoires" })
                Console.WriteLine(Expect.Text(Expect.Run(catalog, none, "collection", type, Opt("manquants", "facile"))).Replace(" | ", Environment.NewLine));
        }
        Console.WriteLine("Collections : vérifications OK.");
    }

    internal static Dictionary<string, string> Opt(params string[] flags) => flags.ToDictionary(flag => flag, _ => "true");

    private sealed record Missing(string Difficulty, bool Easy);

    /// <summary>Reads Data.manquants through its JSON form, as `--json` prints it.</summary>
    private static List<Missing> Json(GuideReply reply, string property)
    {
        using var document = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(reply.Data));
        return [.. document.RootElement.GetProperty(property).EnumerateArray()
            .Select(row => new Missing(row.GetProperty("difficulte").GetString()!, row.GetProperty("facile").GetBoolean()))];
    }
}
