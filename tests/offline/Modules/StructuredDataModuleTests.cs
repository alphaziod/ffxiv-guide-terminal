// Tests of the structured `Data` of carte, chasse, vol, quete, objet, journal and zone,
// and of the guarantee that their text lines did not change.

using System.Text.Json;
using System.Text.RegularExpressions;
using GuideFFXIVTerminal;

internal static class StructuredDataModuleTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static GuideReply Ask(GameCatalog catalog, ICharacter character, string mode, string query = "", string? cible = null, IMapDisplay? map = null) =>
        new Guide(catalog, character, null, map, new MemoryActivityLog()).Run(new GuideRequest(1, mode, query, Cible: cible, Fuseau: "Europe/Paris"));

    private static JsonElement Json(GuideReply reply) => JsonSerializer.SerializeToElement(reply.Data, Web);

    internal static void Run(GameCatalog catalog)
    {
        var player = new TestCharacter();
        var hunter = new TestCharacter { Bills = [new HuntBill(0, 3, [1, 0, 3, 0, 0])] };
        var elite = new TestCharacter { Bills = [new HuntBill(4, 53, [0, 0, 0, 0, 0])] };
        var scenarios = new (string Title, Func<GuideReply> Reply)[]
        {
            ("carte quete", () => Ask(catalog, player, "carte", "65575", "quete", new RecordingMap())),
            ("carte quete en cours", () => Ask(catalog, player, "carte", "66747", "quete", new RecordingMap())),
            ("carte objet cuivre", () => Ask(catalog, player, "carte", "Minerai de cuivre", "objet", new RecordingMap())),
            ("carte objet 5106", () => Ask(catalog, player, "carte", "5106", "objet", new RecordingMap())),
            ("carte objet gobie", () => Ask(catalog, player, "carte", "Gobie de Merlthor", "objet", new RecordingMap())),
            ("carte vents", () => Ask(catalog, player, "carte", "Steppe d'Azim", "vents", new RecordingMap())),
            ("carte chasse", () => Ask(catalog, elite, "carte", "", "chasse", new RecordingMap())),
            ("carte efface", () => Ask(catalog, player, "carte", "", "efface", new RecordingMap())),
            ("chasse", () => Ask(catalog, hunter, "chasse")),
            ("chasse carte", () => Ask(catalog, elite, "chasse", "", null, new RecordingMap())),
            ("chasse vide", () => Ask(catalog, player, "chasse")),
            ("vol", () => Ask(catalog, player, "vol")),
            ("vol zone", () => Ask(catalog, player, "vol", "Steppe d'Azim")),
            ("vol zone libre", () => Ask(catalog, player, "vol", "Highlands occidentales")),
            ("vol ici", () => Ask(catalog, player, "vol", "ici")),
            ("quete 65575", () => Ask(catalog, player, "quete", "65575")),
            ("quete nom", () => Ask(catalog, player, "quete", "Bienvenue à Gridania")),
            ("quete en cours", () => Ask(catalog, player, "quete", "66747")),
            ("quete terminée", () => Ask(catalog, player, "quete", "66740")),
            ("quete relique", () => Ask(catalog, new TestCharacter { CurrentJobLevel = 100 }, "quete", "66655")),
            ("quete bloquée", () => Ask(catalog, player, "quete", "68052")),
            ("quete ambiguë", () => Ask(catalog, player, "quete", "Gridania")),
            ("objet 5106", () => Ask(catalog, player, "objet", "5106")),
            ("objet 5352", () => Ask(catalog, player, "objet", "5352")),
            ("objet cuivre", () => Ask(catalog, player, "objet", "Minerai de cuivre")),
            ("objet gobie", () => Ask(catalog, player, "objet", "Gobie de Merlthor")),
            ("objet ambigu", () => Ask(catalog, player, "objet", "potion")),
            ("journal", () => Ask(catalog, player, "journal")),
            ("zone nom", () => Ask(catalog, player, "zone", "Vieille Gridania")),
            ("zone ici", () => Ask(catalog, player, "zone", "")),
            ("zone toutes", () => Ask(catalog, player, "zone", "toutes")),
        };

        // Text guarantee: GFT_DUMP_LINES=file writes every line of every scenario (and returns); the same dump taken
        // before and after the change of the plugin must be identical.
        if (Environment.GetEnvironmentVariable("GFT_DUMP_LINES") is { Length: > 0 } dump)
        {
            File.WriteAllLines(dump, scenarios.SelectMany(scenario =>
            {
                var reply = scenario.Reply();
                return reply.Lines.Select(line => $"[{scenario.Title}|{reply.Ok}] {line}").Prepend($"## {scenario.Title} ok={reply.Ok} lines={reply.Lines.Count}");
            }));
            if (Environment.GetEnvironmentVariable("GFT_DUMP_ONLY") is not null)
                return;
        }
        if (Environment.GetEnvironmentVariable("GFT_SHOW_JSON") is not null)
            foreach (var scenario in scenarios)
            {
                var reply = scenario.Reply();
                var json = reply.Data is null ? "null" : JsonSerializer.Serialize(reply.Data, Web);
                Console.WriteLine($"=== {scenario.Title} ok={reply.Ok}\n{string.Join("\n", reply.Lines.Take(8))}\n--- {(json.Length > 1800 ? json[..1800] + "…" : json)}");
            }

        Checks(catalog, player, hunter, elite);
        Console.WriteLine("Données structurées : vérifications OK.");
    }

    private static JsonElement P(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value : throw new Exception($"propriété JSON « {name} » absente de {element.GetRawText()[..Math.Min(200, element.GetRawText().Length)]}");

    private static void CheckPoints(JsonElement points, string context)
    {
        foreach (var point in points.EnumerateArray())
            Expect.That(P(point, "nom").GetString() is { Length: > 0 } && P(point, "zone").GetString() is { Length: > 0 }
                && P(point, "x").ValueKind == JsonValueKind.Number && P(point, "y").ValueKind == JsonValueKind.Number
                && Math.Round(P(point, "x").GetDouble(), 1) == P(point, "x").GetDouble() && P(point, "x").GetDouble() is > 0 and < 60,
                $"{context} : point complet (nom, zone, x, y) : {point.GetRawText()}");
    }

    private static void CheckMap(JsonElement map, GuideReply reply, int shown, string context)
    {
        var points = P(map, "points");
        var announced = int.Parse(Regex.Match(reply.Lines[0], @"· (\d+) point\(s\) marqué").Groups[1].Value);
        Expect.That(P(map, "places").GetInt32() == points.GetArrayLength() && points.GetArrayLength() == announced && announced == shown,
            $"{context} : places == points == annoncé == posé ({P(map, "places").GetInt32()}/{points.GetArrayLength()}/{announced}/{shown})");
        Expect.That(!P(map, "efface").GetBoolean() && P(map, "titre").GetString() is { Length: > 0 }, $"{context} : titre et efface=false");
        CheckPoints(points, context);
        CheckPoints(P(map, "ailleurs"), context + " (ailleurs)");
    }

    private static void Checks(GameCatalog catalog, TestCharacter player, TestCharacter hunter, TestCharacter elite)
    {
        // Property names are camelCase with JsonSerializerDefaults.Web (the bridge's options).
        foreach (var (query, cible) in new[] { ("65575", "quete"), ("66747", "quete"), ("Minerai de cuivre", "objet"), ("5106", "objet"), ("Gobie de Merlthor", "objet"), ("Steppe d'Azim", "vents") })
        {
            var map = new RecordingMap();
            var reply = Ask(catalog, player, "carte", query, cible, map);
            Expect.That(reply.Ok && reply.Data is MapData, $"carte {cible} {query} : Data");
            CheckMap(Json(reply), reply, map.Pins.Count, $"carte {cible} {query}");
        }
        var copper = Json(Ask(catalog, player, "carte", "Minerai de cuivre", "objet", new RecordingMap()));
        Expect.That(P(copper, "ailleurs").GetArrayLength() == 5 && P(copper, "points")[0].GetProperty("x").GetDouble() == 19.2
            && P(copper, "points")[0].GetProperty("zone").GetString() == "Thanalan central", "carte cuivre : point d’extraction et 5 points d’autres cartes");
        // carte zone NOM X Y: one flag at those map coordinates (the terminal folds --coord X Y into the query).
        foreach (var asked in new[] { "Solution Neuf 22.3 16.7", "\"Solution Neuf\" X 22,3 Y 16,7" })
        {
            var flag = Json(Ask(catalog, player, "carte", asked, "zone", new RecordingMap()));
            Expect.That(P(flag, "points").GetArrayLength() == 1
                && Math.Abs(P(flag, "points")[0].GetProperty("x").GetDouble() - 22.3) < 0.15
                && Math.Abs(P(flag, "points")[0].GetProperty("y").GetDouble() - 16.7) < 0.15
                && P(flag, "points")[0].GetProperty("zone").GetString() == "Solution Neuf", "carte zone coordonnées : " + asked);
        }
        Expect.That(!Ask(catalog, player, "carte", "Solution Neuf", "zone", new RecordingMap()).Ok, "carte zone sans coordonnées : erreur claire");
        Expect.That(!Ask(catalog, player, "carte", "Solution Neuf 60 2", "zone", new RecordingMap()).Ok, "carte zone hors carte : erreur claire");
        var welcome = Json(Ask(catalog, player, "carte", "65575", "quete", new RecordingMap()));
        Expect.That(P(welcome, "points")[0].GetProperty("x").GetDouble() == 13.6 && P(welcome, "points")[0].GetProperty("y").GetDouble() == 14.1
            && P(welcome, "points")[0].GetProperty("zone").GetString() == "Nouvelle Gridania", "carte quête 65575 : X 13,6 · Y 14,1 à Nouvelle Gridania");
        var azim = Json(Ask(catalog, player, "carte", "Steppe d'Azim", "vents", new RecordingMap()));
        Expect.That(P(azim, "points").EnumerateArray().Any(point => point.GetProperty("x").GetDouble() == 23.6 && point.GetProperty("y").GetDouble() == 20.5), "carte vents : X 23,6 · Y 20,5");
        var cleared = Ask(catalog, player, "carte", "", "efface", new RecordingMap());
        var clearedJson = Json(cleared);
        Expect.That(P(clearedJson, "efface").GetBoolean() && P(clearedJson, "places").GetInt32() == 0 && P(clearedJson, "points").GetArrayLength() == 0
            && cleared.Lines.SequenceEqual(["Marqueur retiré de la carte."]), "carte efface : efface=true, places=0, points=[]");
        Expect.That(Ask(catalog, player, "carte", "", "chasse", new RecordingMap()).Data is null && Ask(catalog, player, "carte", "zzzz", "quete", new RecordingMap()).Data is null, "les erreurs de carte n’ont pas de Data");
        var eliteMap = new RecordingMap();
        var eliteReply = Ask(catalog, elite, "carte", "", "chasse", eliteMap);
        CheckMap(Json(eliteReply), eliteReply, eliteMap.Pins.Count, "carte chasse");

        // chasse
        var huntReply = Ask(catalog, hunter, "chasse");
        var hunt = Json(huntReply);
        var bill = P(hunt, "billets")[0];
        var targets = P(bill, "cibles");
        Expect.That(P(bill, "nom").GetString() == "Contrats de chasse" && targets.GetArrayLength() == 5 && P(hunt, "carte").ValueKind == JsonValueKind.Null, "chasse : un billet, 5 cibles, pas de carte sans écran");
        Expect.That(P(targets[0], "nom").GetString() == "Sahuagin écaille-des-profondeurs" && P(targets[0], "tues").GetInt32() == 1 && P(targets[0], "requis").GetInt32() == 3
            && P(targets[0], "zone").GetString() == "Noscea occidentale" && P(targets[0], "alea").ValueKind == JsonValueKind.Null, "chasse : compteurs et zone de la première cible");
        Expect.That(P(targets[3], "alea").GetString() == "Défi : se forger des chimères".Replace(" :", " :"), "chasse : nom de l’ALÉA " + P(targets[3], "alea").GetString());
        Expect.That(Json(Ask(catalog, player, "chasse")).GetProperty("billets").GetArrayLength() == 0, "chasse sans billet : liste vide");
        var openedMap = new RecordingMap();
        var opened = Ask(catalog, elite, "chasse", "", null, openedMap);
        var openedJson = Json(opened);
        var eliteTargets = P(P(openedJson, "billets")[0], "cibles");
        Expect.That(openedMap.Pins.Count > 0 && P(openedJson, "carte").ValueKind == JsonValueKind.Object, "chasse : carte ouverte renvoyée");
        CheckMap(P(openedJson, "carte"), new GuideReply(true, [$"Carte : x · {openedMap.Pins.Count} point(s) marqué(s)."]), openedMap.Pins.Count, "chasse carte");
        Expect.That(eliteTargets[0].GetProperty("points").GetArrayLength() >= 3, "chasse : points de la cible d’élite");
        CheckPoints(eliteTargets[0].GetProperty("points"), "chasse élite");

        // vol
        var flight = Json(Ask(catalog, player, "vol"));
        var regions = P(flight, "regions");
        var azimRegion = regions.EnumerateArray().Single(region => P(region, "zone").GetString() == "Steppe d'Azim");
        Expect.That(P(azimRegion, "territoire").GetUInt32() == 622 && P(azimRegion, "extension").GetString() == "Stormblood" && !P(azimRegion, "volDebloque").GetBoolean()
            && P(azimRegion, "ventsObtenus").GetInt32() == 2 && P(azimRegion, "ventsTotal").GetInt32() == 4
            && P(azimRegion, "quetesFaites").GetInt32() == 1 && P(azimRegion, "quetesTotal").GetInt32() == 5, "vol : Steppe d’Azim 2/4 vents, 1/5 quêtes : " + azimRegion.GetRawText());
        var azimText = Ask(catalog, player, "vol");
        Expect.That(azimText.Lines.Any(line => line.Contains("Steppe d'Azim : vents du terrain 2/4 obtenus · quêtes de vol 1/5 faites (4 restantes")), "vol : le texte dit ce qui est obtenu (2/4) et fait (1/5)");
        var detail = Json(Ask(catalog, player, "vol", "Steppe d'Azim"));
        var currents = P(detail, "vents");
        Expect.That(P(detail, "zone").GetString() == "Steppe d'Azim" && P(detail, "territoire").GetUInt32() == 622 && currents.GetArrayLength() == 9
            && currents.EnumerateArray().Count(current => !P(current, "obtenu").GetBoolean()) == 6 && currents.EnumerateArray().Count(current => P(current, "quete").ValueKind == JsonValueKind.Number) == 5,
            "vol Steppe d’Azim : 9 éléments, 6 manquants, 5 quêtes");
        Expect.That(currents.EnumerateArray().Any(current => P(current, "nom").GetString() == "Vent du terrain n°3" && P(current, "x").GetDouble() == 23.6 && P(current, "y").GetDouble() == 20.5 && P(current, "quete").ValueKind == JsonValueKind.Null)
            && currents.EnumerateArray().Any(current => P(current, "quete").ValueKind == JsonValueKind.Number && P(current, "quete").GetUInt32() == 68052 && P(current, "nom").GetString() == "Jubilation collective"), "vol : vent n°3 et quête 68052");
        var here = Json(Ask(catalog, player, "vol", "ici"));
        Expect.That(P(here, "territoire").GetUInt32() == 137 && P(here, "volDebloque").GetBoolean(), "vol ici : Noscea orientale débloquée");

        // quête
        var welcomeQuest = Ask(catalog, player, "quete", "65575");
        var quest = Json(welcomeQuest);
        Expect.That(P(quest, "id").GetUInt32() == 65575 && P(quest, "nom").GetString() == "Bienvenue à Gridania" && P(quest, "etat").GetString() == "accessible"
            && P(quest, "niveau").GetInt32() == 1 && P(quest, "extension").GetString() == "A Realm Reborn", "quête 65575 : id, nom, état, niveau, extension");
        var start = P(quest, "depart");
        Expect.That(P(start, "pnj").GetString() == "Bertennant" && P(start, "zone").GetString() == "Nouvelle Gridania" && P(start, "x").GetDouble() == 13.6 && P(start, "y").GetDouble() == 14.1
            && welcomeQuest.Lines[0] == "Bienvenue à Gridania [#65575] — accessible" && welcomeQuest.Lines.Any(line => line.Contains("Bertennant — Nouvelle Gridania (X 13.6 · Y 14.1)")), "quête 65575 : départ Bertennant");
        Expect.That(Json(Ask(catalog, player, "quete", "Bienvenue à Gridania")).GetProperty("id").GetUInt32() == 65575, "quête par nom");
        var active = Json(Ask(catalog, player, "quete", "66747"));
        Expect.That(P(active, "etat").GetString()!.StartsWith("en cours") && P(active, "objectifs").GetArrayLength() == 1 && P(active, "depart").ValueKind == JsonValueKind.Null, "quête en cours : état et objectif");
        Expect.That(Json(Ask(catalog, player, "quete", "66740")).GetProperty("etat").GetString() == "terminée", "quête terminée");
        var blocked = Json(Ask(catalog, new TestCharacter { CurrentJobLevel = 100 }, "quete", "66655"));
        var prerequisites = P(blocked, "prerequis");
        Expect.That(P(blocked, "etat").GetString() == "bloquée" && prerequisites.GetArrayLength() == 29 && P(prerequisites[0], "id").GetUInt32() == 65849 && P(prerequisites[0], "nom").GetString() == "Le brise-roc"
            && P(blocked, "blocages").GetArrayLength() > 0 && P(P(blocked, "depart"), "etherite").GetString() == "Radeau de la Calebasse", "quête bloquée : 29 prérequis dont 65849, blocages, éthérite");
        Expect.That(Ask(catalog, player, "quete", "Gridania").Data is null && Ask(catalog, player, "quete", "999999999").Data is null, "quête ambiguë ou inconnue : pas de Data");
        var itemQuest = catalog.QuestIds.Where(id => !player.Completed(id) && player.Sequence(id) is null)
            .Select(id => (Id: id, Items: catalog.QuestScriptItems(catalog.Sheet<Lumina.Excel.Sheets.Quest>().GetRow(id)).ToArray())).FirstOrDefault(row => row.Items.Length > 0);
        Expect.That(itemQuest.Items is { Length: > 0 }, "le catalogue contient une quête qui demande des objets");
        var itemReply = Ask(catalog, player, "quete", itemQuest.Id.ToString());
        var withItems = Json(itemReply);
        var wanted = P(withItems, "objets").EnumerateArray().ToArray();
        Expect.That(wanted.Length > 0 && wanted.All(entry => P(entry, "id").GetUInt32() > 0 && P(entry, "nom").GetString()!.Length > 0 && P(entry, "possede").GetInt32() >= 0
            && itemReply.Lines.Any(line => line.Contains("Objets demandés") && line.Contains($"{P(entry, "nom").GetString()} [#{P(entry, "id").GetUInt32()}]"))),
            $"quête {itemQuest.Id} : objets demandés structurés comme le texte");

        // objet
        var copperItem = Ask(catalog, player, "objet", "5106");
        var item = Json(copperItem);
        Expect.That(P(item, "id").GetUInt32() == 5106 && P(item, "nom").GetString() == "Minerai de cuivre" && P(item, "inventaire").GetInt32() == 0 && P(item, "repartition").ValueKind == JsonValueKind.Null,
            "objet 5106 : id, nom, inventaire, répartition");
        var sources = P(item, "sources").EnumerateArray().ToArray();
        var textSources = copperItem.Lines.Where(line => line.StartsWith("Échangeable") || line.StartsWith("Vendeur") || line.StartsWith("Récolte") || line.StartsWith("Récompense de quête")).ToArray();
        Expect.That(sources.Select(source => P(source, "texte").GetString()).SequenceEqual(textSources) && sources.Any(source => P(source, "type").GetString() == "vendeur")
            && sources.Any(source => P(source, "type").GetString() == "récolte") && sources.Any(source => P(source, "type").GetString() == "marché") && sources.Any(source => P(source, "type").GetString() == "quête"),
            "objet 5106 : une source par ligne affichée, avec leur type");
        var vendors = P(item, "vendeurs");
        Expect.That(vendors.GetArrayLength() >= 4 && P(vendors[0], "pnj").GetString() == "O'rhoyod" && P(vendors[0], "zone").GetString() == "Vieille Gridania" && P(vendors[0], "x").GetDouble() == 14.4
            && P(vendors[0], "y").GetDouble() == 8.9 && P(vendors[0], "prix").GetInt32() > 0, "objet 5106 : vendeur O'rhoyod à Vieille Gridania (14,4 · 8,9) avec prix");
        Expect.That(P(item, "quetes").EnumerateArray().Any(entry => P(entry, "id").GetUInt32() == 65810 && P(entry, "nom").GetString() == "Se forger un caractère de bronze"), "objet 5106 : quête liée 65810");
        Expect.That(Json(Ask(catalog, player, "objet", "5352")).GetProperty("inventaire").GetInt32() == 2, "objet 5352 : inventaire 2");
        Expect.That(Json(Ask(catalog, player, "objet", "Gobie de Merlthor")).GetProperty("sources").EnumerateArray().Any(source => P(source, "type").GetString() == "pêche"), "objet de pêche : type pêche");
        Expect.That(Ask(catalog, player, "objet", "zzzzzz").Data is null, "objet inconnu : pas de Data");

        // journal
        var journalReply = Ask(catalog, player, "journal");
        var journal = Json(journalReply);
        Expect.That(journal.GetArrayLength() == 2 && journal.EnumerateArray().All(entry => P(entry, "etape").GetInt32() == 1 && P(entry, "objectifs").GetArrayLength() > 0)
            && journal.EnumerateArray().Any(entry => P(entry, "id").GetUInt32() == 66747 && P(entry, "nom").GetString() == "La joie de la chasse aux trésors" && P(entry, "zone").GetString() == "Noscea orientale"), "journal : 2 quêtes en cours avec étape, objectifs, zone");

        // zone
        var zoneReply = Ask(catalog, player, "zone", "Vieille Gridania");
        var zone = Json(zoneReply);
        var listedQuests = P(zone, "quetes").EnumerateArray().ToArray();
        var textRows = zoneReply.Lines.Where(line => line.StartsWith("  - [")).ToArray();
        Expect.That(P(zone, "zone").GetString() == "Vieille Gridania" && P(zone, "territoire").GetUInt32() == 133 && listedQuests.Length == textRows.Length && listedQuests.Length == 89
            && listedQuests.Select(entry => $"  - [{P(entry, "couleur").GetString()} · {P(entry, "etat").GetString()}] {P(entry, "nom").GetString()} [#{P(entry, "id").GetUInt32()}] · niv. {P(entry, "niveau").GetInt32()}").SequenceEqual(textRows),
            "zone : les quêtes structurées sont exactement les lignes du texte");
        var mellaine = listedQuests.First(entry => P(entry, "id").GetUInt32() == 65556);
        Expect.That(P(mellaine, "x").GetDouble() == 8.4 && P(mellaine, "y").GetDouble() == 9.0 && P(mellaine, "couleur").GetString() == "non bleue" && P(mellaine, "etat").GetString() == "accessible", "zone : Mellaine X 8,4 · Y 9,0");
        Expect.That(Json(Ask(catalog, player, "zone", "")).GetProperty("territoire").GetUInt32() == 137, "zone ici : territoire 137");
        Expect.That(Ask(catalog, player, "zone", "toutes").Data is null && Ask(catalog, player, "zone", "zzzzzz").Data is null, "zone toutes et erreurs : sans Data");

        // known text lines stay as before
        Expect.That(Ask(catalog, player, "carte", "65575", "quete", new RecordingMap()).Lines.SequenceEqual(
            ["Carte : Bienvenue à Gridania · départ · 1 point(s) marqué(s). Le marqueur précédent est remplacé.", "  - Départ de Bienvenue à Gridania — Nouvelle Gridania (X 13.6 · Y 14.1)"]), "lignes de carte inchangées");
    }
}
