// Tests of the enriched structured data of `quete` and `chasse` (type, destination, suite, débloque, récompenses,
// monnaie, marchands, nature des points) on real quests and simulated mark bills.

using System.Text.Json;
using GuideFFXIVTerminal;

internal static class QuetesEnrichmentModuleTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static JsonElement Json(GuideReply reply) => JsonSerializer.SerializeToElement(reply.Data, Web);

    private static JsonElement P(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value : throw new Exception($"propriété JSON « {name} » absente : {element.GetRawText()[..Math.Min(160, element.GetRawText().Length)]}");

    private static JsonElement Quest(GameCatalog catalog, ICharacter character, uint id) => Json(Expect.Run(catalog, character, "quete", id.ToString()));

    internal static void Run(GameCatalog catalog)
    {
        var player = new TestCharacter();

        // 65575 : quête annexe de départ, destination, suite, récompense en gils.
        var welcome = Quest(catalog, player, 65575);
        Expect.That(P(welcome, "type").GetString() == "annexe" && P(welcome, "genre").GetString() == "Sombrelinceul" && P(welcome, "categorie").GetString() == "Sombrelinceul",
            "quête 65575 : type annexe, genre Sombrelinceul");
        var destination = P(welcome, "destination");
        Expect.That(P(destination, "pnj").GetString() == "Miounne" && P(destination, "zone").GetString() == "Nouvelle Gridania"
            && P(destination, "x").GetDouble() == 11.7 && P(destination, "y").GetDouble() == 13.6, "quête 65575 : destination Miounne, Nouvelle Gridania (11,7 · 13,6)");
        Expect.That(P(welcome, "gils").GetInt32() == 103 && P(welcome, "experienceFacteur").GetInt32() == 400 && P(welcome, "recompenses").GetArrayLength() == 0, "quête 65575 : 103 gils, facteur d’expérience 400, aucun objet");
        var next = P(welcome, "suite");
        Expect.That(P(welcome, "suiteTotal").GetInt32() == 4 && next.GetArrayLength() == 4 && next.EnumerateArray().Any(entry => P(entry, "id").GetUInt32() == 65537 && P(entry, "nom").GetString() == "Savoir tendre la main")
            && next.EnumerateArray().All(entry => P(entry, "etat").GetString() is { Length: > 0 } && P(entry, "etat").GetString() != "terminée"), "quête 65575 : suite = 4 quêtes dont 65537, aucune « terminée »");
        Expect.That(!P(welcome, "principaleNonTerminee").GetBoolean() && P(welcome, "depart").TryGetProperty("etheriteSecondaire", out _), "quête 65575 : pas principale, depart.etheriteSecondaire présent");

        // Quête de job (guerrier) : éthérite secondaire, récompense d’objet, suite.
        var job = Quest(catalog, new TestCharacter { CurrentJobLevel = 100 }, 66655);
        Expect.That(P(job, "type").GetString() == "job" && P(job, "genre").GetString() == "Quêtes de guerrier", "quête 66655 : type job, genre Quêtes de guerrier");
        Expect.That(P(P(job, "depart"), "etheriteSecondaire").GetString() is { Length: > 0 } && P(P(job, "depart"), "etherite").GetString() == "Radeau de la Calebasse", "quête 66655 : éthérite et sous-éthérite de départ");
        var reward = P(job, "recompenses")[0];
        Expect.That(P(reward, "id").GetUInt32() == 1816 && P(reward, "nom").GetString() == "Bravura" && P(reward, "quantite").GetInt32() == 1 && !P(reward, "optionnel").GetBoolean(), "quête 66655 : récompense Bravura ×1, non optionnelle");
        Expect.That(P(job, "suite").EnumerateArray().Any(entry => P(entry, "id").GetUInt32() == 66971), "quête 66655 : suite 66971");

        // Quête bleue : ce qu’elle débloque (vol, vent éthéré).
        var blue = Quest(catalog, player, 68911);
        Expect.That(P(blue, "type").GetString() == "bleue" && P(blue, "genre").GetString() == "Amh Araeng", "quête 68911 : type bleue");
        var unlocked = P(blue, "debloque").EnumerateArray().ToArray();
        Expect.That(unlocked.Any(entry => P(entry, "type").GetString() == "vol" && P(entry, "nom").GetString() == "Vol · Amh Araeng" && P(entry, "id").GetUInt32() > 0)
            && unlocked.Any(entry => P(entry, "type").GetString() == "fonction" && P(entry, "nom").GetString() == "Vent éthéré"), "quête 68911 : débloque le vol d’Amh Araeng et le vent éthéré");

        // Quête de l’épopée avec suite plafonnée et choix de récompense.
        var main = Quest(catalog, player, 68067);
        Expect.That(P(main, "type").GetString() == "principale" && P(main, "principaleNonTerminee").GetBoolean(), "quête 68067 : principale non terminée");
        Expect.That(P(main, "suite").GetArrayLength() <= QuestEnrichment.MaxFollowers && P(main, "suiteTotal").GetInt32() >= P(main, "suite").GetArrayLength()
            && P(main, "suite").EnumerateArray().Any(entry => P(entry, "id").GetUInt32() == 68068 && P(entry, "nom").GetString() == "Lakshmi"), "quête 68067 : suite plafonnée, contient Lakshmi");
        var choices = P(main, "recompenses").EnumerateArray().ToArray();
        Expect.That(choices.Length >= 3 && choices.All(entry => P(entry, "optionnel").GetBoolean()) && choices.Any(entry => P(entry, "id").GetUInt32() == 5718 && P(entry, "quantite").GetInt32() == 3), "quête 68067 : récompenses au choix (matéria ×3)");
        var done = Quest(catalog, new TestCharacter { CompletedQuests = new HashSet<uint> { 68067 } }, 68067);
        Expect.That(P(done, "etat").GetString() == "terminée" && !P(done, "principaleNonTerminee").GetBoolean(), "quête principale terminée : principaleNonTerminee = false");

        // Quêtes de types variés : tout est cohérent et une donnée inconnue n’est jamais « terminée ».
        var kinds = new[] { (66644, "classe"), (68674, "saisonnière"), (68603, "tribale"), (66668, "compagnie"), (69659, "rôle") };
        foreach (var (id, type) in kinds)
        {
            var quest = Quest(catalog, player, (uint)id);
            Expect.That(P(quest, "type").GetString() == type && P(quest, "etat").GetString() != "terminée" && !P(quest, "principaleNonTerminee").GetBoolean(), $"quête {id} : type {type}");
        }
        var all = catalog.QuestIds.Select(id => catalog.Sheet<Lumina.Excel.Sheets.Quest>().GetRow(id)).Select(row => QuestEnrichment.For(catalog).Kind(row).Type).Distinct().Order().ToArray();
        Expect.That(all.SequenceEqual(new[] { "annexe", "bleue", "classe", "compagnie", "job", "principale", "rôle", "saisonnière", "tribale" }.Order()), "types de quêtes : " + string.Join(",", all));
        var inProgress = Json(Expect.Run(catalog, player, "quete", "66747"));
        Expect.That(P(inProgress, "etat").GetString()!.StartsWith("en cours") && P(inProgress, "destination").ValueKind is JsonValueKind.Object or JsonValueKind.Null, "quête en cours : état inchangé");

        // chasse : récompenses, monnaie, marchands, nature des points.
        var hunter = new TestCharacter { Bills = [new HuntBill(0, 3, [1, 0, 3, 0, 0])] };
        var hunt = Json(Expect.Run(catalog, hunter, "chasse"));
        var bill = P(hunt, "billets")[0];
        var targets = P(bill, "cibles").EnumerateArray().ToArray();
        var first = targets[0];
        Expect.That(P(P(first, "recompenses"), "gils").GetInt32() == 1000 && P(P(first, "recompenses"), "quantiteMonnaie").GetInt32() == 8 && P(P(first, "recompenses"), "experience").GetInt32() == 0
            && P(P(first, "monnaie"), "id").GetUInt32() == 27 && P(P(first, "monnaie"), "nom").GetString() == "Insigne allié", "chasse : cible 1 = 1000 gils + 8 insignes alliés");
        var merchants = P(first, "marchands").EnumerateArray().ToArray();
        Expect.That(merchants.Length > 0 && merchants.All(merchant => P(merchant, "pnj").GetString() is { Length: > 0 } && P(merchant, "zone").GetString() is { Length: > 0 }
            && P(merchant, "x").ValueKind == JsonValueKind.Number && P(merchant, "y").ValueKind == JsonValueKind.Number && P(merchant, "etherite").GetString() is { Length: > 0 }), "chasse : marchands avec PNJ, zone, x, y, éthérite");
        Expect.That(P(P(bill, "recompenses"), "gils").GetInt32() == targets.Sum(target => P(P(target, "recompenses"), "gils").GetInt32())
            && P(P(bill, "recompenses"), "quantiteMonnaie").GetInt32() == targets.Sum(target => P(P(target, "recompenses"), "quantiteMonnaie").GetInt32())
            && P(P(bill, "monnaie"), "id").GetUInt32() == 27 && P(bill, "marchands").GetArrayLength() == merchants.Length, "chasse : total du billet = somme des cibles");
        var rewards = HuntRewards.For(catalog);
        foreach (var currency in new uint[] { 27, 10307, 26533 })
            Expect.That(rewards.Merchants(currency).Length > 0, $"chasse : la monnaie {currency} a des marchands localisés");

        var elite = new TestCharacter { Bills = [new HuntBill(4, 53, [0, 0, 0, 0, 0])] };
        var eliteJson = Json(Expect.Run(catalog, elite, "chasse", "", map: new RecordingMap()));
        var eliteTarget = P(P(eliteJson, "billets")[0], "cibles")[0];
        var points = P(eliteTarget, "points").EnumerateArray().ToArray();
        Expect.That(points.Length >= 3 && points.All(point => P(point, "nature").GetString() is "possible" or "observé"), "chasse élite : chaque point a une nature possible/observé");
        Expect.That(points.Where(point => P(point, "nom").GetString()!.Contains("point d’apparition possible")).All(point => P(point, "nature").GetString() == "possible")
            && points.All(point => P(point, "nature").GetString() == "possible" || !P(point, "nom").GetString()!.Contains("point d’apparition")), "chasse élite : un point d’apparition n’est jamais « observé »");
        Expect.That(P(P(eliteTarget, "recompenses"), "gils").GetInt32() == 5000 && P(P(eliteTarget, "monnaie"), "id").GetUInt32() == 27, "chasse élite : 5000 gils, insignes alliés");
        var cartePoints = P(P(eliteJson, "carte"), "points").EnumerateArray().ToArray();
        Expect.That(cartePoints.Length > 0 && cartePoints.All(point => P(point, "nature").GetString() is "possible" or "observé"), "carte chasse : nature sur chaque point");
        Console.WriteLine("Enrichissement quêtes et chasse : vérifications OK.");
    }
}
