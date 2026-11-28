// Tests of `mission` and `autour` on the real game sheets.

using System.Text.Json;
using GuideFFXIVTerminal;

internal static class ContenusModuleTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    internal static void Run(GameCatalog catalog)
    {
        MissionTests(catalog);
        AutourTests(catalog);
        Console.WriteLine("Contenus (mission, autour) : vérifications OK.");
    }

    private static JsonElement Json(GuideReply reply) => JsonSerializer.SerializeToElement(reply.Data, Web);

    private static GuideReply Ask(GameCatalog catalog, ICharacter character, string mode, string query)
    {
        var reply = Expect.Run(catalog, character, mode, query);
        if (Environment.GetEnvironmentVariable("SHOW_CONTENUS") is not null)
            Console.WriteLine($"=== {mode} {query}{Environment.NewLine}{string.Join(Environment.NewLine, reply.Lines)}{Environment.NewLine}{JsonSerializer.Serialize(reply.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}");
        return reply;
    }

    private static void Keys(JsonElement element, string where, params string[] keys)
    {
        foreach (var key in keys)
            Expect.That(element.TryGetProperty(key, out _), $"{where} : clé JSON « {key} » absente");
    }

    private static void MissionTests(GameCatalog catalog)
    {
        var duties = new Dictionary<uint, DutyState> { [4] = new(4, true, true) };
        var character = new TestCharacter { Snapshot = new ActivitySnapshot { Duties = duties } };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sastasha = Ask(catalog, character, "mission", "Sastasha");
        var first = sw.ElapsedMilliseconds;
        Console.WriteLine($"mission : premier appel {first} ms");
        Expect.That(sastasha.Ok && sastasha.Data is MissionCard, "Sastasha : fiche unique : " + Expect.Text(sastasha));
        var json = Json(sastasha);
        Keys(json, "Sastasha", "id", "nom", "type", "niveau", "niveauObjet", "taille", "renforts", "debloque", "termine", "deblocage", "recompenses", "roulettes", "restrictions");
        Expect.That(json.GetProperty("nom").GetString() == "Sastasha" && json.GetProperty("id").GetUInt32() == 4, "Sastasha : nom et id");
        Expect.That(json.GetProperty("niveau").GetInt32() == 15, "Sastasha : niveau 15");
        var size = json.GetProperty("taille");
        Expect.That(size.GetProperty("total").GetInt32() == 4 && size.GetProperty("tanks").GetInt32() == 1
            && size.GetProperty("soigneurs").GetInt32() == 1 && size.GetProperty("dps").GetInt32() == 2, "Sastasha : 4 joueurs, 1 tank, 1 soigneur, 2 DPS");
        Expect.That(json.GetProperty("renforts").GetBoolean(), "Sastasha : renforts de mission");
        Expect.That(json.GetProperty("debloque").GetBoolean() && json.GetProperty("termine").GetBoolean(), "Sastasha : débloquée et terminée lues du relevé");
        Expect.That(json.GetProperty("roulettes").EnumerateArray().Any(), "Sastasha : roulettes");
        var rewards = json.GetProperty("recompenses");
        Keys(rewards, "Sastasha récompenses", "montures", "mascottes", "orchestrions", "equipement", "autres");
        Expect.That(catalog.Supplemental.HasDutyLoot || rewards.GetProperty("raison").GetString()!.Contains("non disponible"),
            "Sastasha : sans Allagan Tools, les récompenses sont « non disponible »");
        Expect.That(Expect.Text(sastasha).Contains("Sastasha"), "Sastasha : texte");

        // Not read: a character without snapshot gives null, not false.
        var unread = Json(Ask(catalog, new TestCharacter(), "mission", "4"));
        Expect.That(unread.GetProperty("termine").ValueKind == JsonValueKind.Null, "sans relevé : terminée = null (non lu)");

        // A story companion dungeon (DawnContent row < 200) and a duty-support one.
        var holminster = Ask(catalog, character, "mission", "Holminster");
        Expect.That(holminster.Ok && Json(holminster).GetProperty("renforts").GetBoolean(), "Holminster : renforts");
        Expect.That(Json(holminster).GetProperty("renfortsMode").GetString() == "compagnons", "Holminster : compagnons de l’histoire");
        Expect.That(Json(sastasha).GetProperty("renfortsMode").GetString() == "renforts", "Sastasha : mode renforts de mission");

        // A raid: 8 players, 2 tanks, 2 healers, 4 DPS; no NPC support.
        var raid = Ask(catalog, character, "mission", "Alexander - Le Cœur du Créateur");
        Expect.That(raid.Ok, "raid : fiche unique : " + Expect.Text(raid));
        var raidJson = Json(raid);
        var raidSize = raidJson.GetProperty("taille");
        Expect.That(raidJson.GetProperty("type").GetString()!.Contains("Raid") && raidSize.GetProperty("total").GetInt32() == 8
            && raidSize.GetProperty("tanks").GetInt32() == 2 && raidSize.GetProperty("soigneurs").GetInt32() == 2 && raidSize.GetProperty("dps").GetInt32() == 4, "raid : 8 joueurs 2/2/4");
        Expect.That(raidJson.GetProperty("niveau").GetInt32() == 60 && raidJson.GetProperty("niveauObjet").ValueKind != JsonValueKind.Null, "raid : niveau 60 et niveau d’objet");

        // A quest-linked unlock: the derived quest carries id, name and where it starts.
        var linked = Ask(catalog, character, "mission", "Dédale bestial - 1er plateau");
        var unlock = Json(linked).GetProperty("deblocage");
        Expect.That(unlock.ValueKind == JsonValueKind.Object && unlock.GetProperty("quete").GetProperty("id").GetUInt32() > 0
            && unlock.GetProperty("quete").GetProperty("nom").GetString()!.Length > 0, "déblocage dérivé : quête {id, nom}");
        Keys(unlock, "déblocage", "pnj", "zone", "x", "y", "etherite");
        Expect.That(Json(sastasha).GetProperty("deblocage").ValueKind == JsonValueKind.Null && Json(sastasha).GetProperty("deblocageRaison").GetString()!.Length > 0,
            "déblocage non dérivable : null avec la raison");

        // Several matches: a list, no single card.
        // With the Allagan Tools loot tables: a trial that drops a mount lists it among the rewards.
        if (catalog.Supplemental.HasDutyLoot)
        {
            var trial = Json(Ask(catalog, character, "mission", "Cratère des tisons (extrême)")).GetProperty("recompenses");
            Expect.That(trial.GetProperty("disponible").GetBoolean() && trial.GetProperty("montures").GetArrayLength() > 0, "récompenses : montures du Cratère des tisons (extrême)");
        }
        var many = Ask(catalog, character, "mission", "Alexander");
        Expect.That(many.Data is not MissionCard && Json(many).GetProperty("total").GetInt32() > 1 && Json(many).GetProperty("correspondances").GetArrayLength() > 1, "plusieurs correspondances : liste");
        Expect.That(!Ask(catalog, character, "mission", "zzz inconnue").Ok, "mission inconnue : erreur");
        Expect.That(!Ask(catalog, character, "mission", "").Ok, "mission sans argument : erreur");

        sw.Restart();
        Ask(catalog, character, "mission", "Sastasha");
        Expect.That(sw.ElapsedMilliseconds < 1000, $"mission : deuxième appel rapide ({sw.ElapsedMilliseconds} ms)");
    }

    private static void AutourTests(GameCatalog catalog)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var forest = Ask(catalog, new TestCharacter(), "autour", "Forêt centrale");
        Console.WriteLine($"autour : premier appel {sw.ElapsedMilliseconds} ms");
        Expect.That(forest.Ok && forest.Data is AutourCard, Expect.Text(forest));
        var json = Json(forest);
        Keys(json, "Forêt centrale", "zone", "territoire", "extension", "region", "categories", "nonSuivi");
        Expect.That(json.GetProperty("zone").GetString() == "Forêt centrale" && json.GetProperty("region").GetString() == "Forêt de Sombrelinceul", "Forêt centrale : zone et région");
        var categories = json.GetProperty("categories");
        Keys(categories, "catégories", "quetes", "vents", "panoramas", "alea", "marques", "marchands", "contenus");
        var quests = categories.GetProperty("quetes");
        Keys(quests, "quêtes", "total", "terminees", "accessibles", "bleuesRestantes", "ensemble");
        // Same set as the `zone` command.
        Expect.That(quests.GetProperty("total").GetInt32() == 48, "Forêt centrale : 48 quêtes comme `zone`");
        Expect.That(quests.GetProperty("accessibles").GetInt32() == 8, "Forêt centrale : 8 accessibles comme `zone`");
        Keys(categories.GetProperty("vents"), "vents", "total", "obtenus", "volDebloque");
        Keys(categories.GetProperty("panoramas"), "panoramas", "total", "vus");
        Expect.That(categories.GetProperty("panoramas").GetProperty("vus").ValueKind == JsonValueKind.Null, "panoramas : null tant que le carnet n’est pas lu");
        var alea = categories.GetProperty("alea");
        Expect.That(alea.GetProperty("total").GetInt32() > 20 && alea.GetProperty("noms").GetArrayLength() > 0, "Forêt centrale : ALÉA");
        Expect.That(!alea.GetProperty("noms").EnumerateArray().Any(name => name.GetString()!.Any(letter => letter >= '぀')), "ALÉA : aucun nom japonais");
        Keys(categories.GetProperty("marques"), "marques", "b", "a", "s");
        Expect.That(categories.GetProperty("contenus").GetArrayLength() > 0, "Forêt centrale : contenus rattachés par quête de déblocage");
        Keys(categories.GetProperty("contenus")[0], "contenu", "id", "nom", "debloque");
        Expect.That(!categories.EnumerateObject().Any(entry => entry.Name.Contains("pourcent", StringComparison.OrdinalIgnoreCase) || entry.Name == "total"), "catégories séparées : aucun total mélangé");
        Expect.That(Expect.Text(forest).Contains("Quêtes :") && Expect.Text(forest).Contains("Vents éthérés :") && Expect.Text(forest).Contains("Panoramas :") && Expect.Text(forest).Contains("ALÉA :")
            && Expect.Text(forest).Contains("Marques de chasse :") && Expect.Text(forest).Contains("Marchands :") && Expect.Text(forest).Contains("Contenus :"), "texte : une ligne par catégorie");
        Expect.That(json.GetProperty("nonSuivi").GetArrayLength() > 0, "nonSuivi renseigné");

        // Dawntrail zone, flight not unlocked.
        var kozama = Ask(catalog, new TestCharacter(), "autour", "Kozama'uka");
        Expect.That(kozama.Ok, Expect.Text(kozama));
        var kozamaJson = Json(kozama);
        Expect.That(kozamaJson.GetProperty("zone").GetString() == "Kozama'uka" && kozamaJson.GetProperty("extension").GetString() == "Dawntrail", "Kozama'uka : zone et extension");
        var vents = kozamaJson.GetProperty("categories").GetProperty("vents");
        Expect.That(vents.GetProperty("total").GetInt32() > 0 && !vents.GetProperty("volDebloque").GetBoolean(), "Kozama'uka : vents à obtenir, vol non débloqué");
        Expect.That(kozamaJson.GetProperty("categories").GetProperty("quetes").GetProperty("total").GetInt32() == 49, "Kozama'uka : 49 quêtes comme `zone`");
        var merchants = kozamaJson.GetProperty("categories").GetProperty("marchands");
        Expect.That(merchants.GetArrayLength() > 0, "Kozama'uka : marchands");
        Keys(merchants[0], "marchand", "pnj", "x", "y", "etherite", "boutiques");

        // The vistas seen come from the game thread snapshot.
        var vistas = VistaCatalog.For(catalog).All.Where(vista => vista.Territory == 148).Select(vista => vista.Id).ToArray();
        var seen = new TestCharacter { ModuleData = new AutourSnapshot(vistas.Take(2).ToHashSet()) };
        var withVistas = Json(Ask(catalog, seen, "autour", "Forêt centrale")).GetProperty("categories").GetProperty("panoramas");
        Expect.That(withVistas.GetProperty("vus").GetInt32() == Math.Min(2, vistas.Length), "panoramas : vus lus du relevé");

        // `ici` uses the character's zone (TestCharacter: 137, Noscea orientale); unknown zone is an error.
        var here = Ask(catalog, new TestCharacter(), "autour", "ici");
        Expect.That(here.Ok && Json(here).GetProperty("territoire").GetUInt32() == 137, "ici : zone du personnage");
        Expect.That(Ask(catalog, new TestCharacter(), "autour", "").Ok, "sans argument : zone actuelle");
        Expect.That(!Ask(catalog, new TestCharacter(), "autour", "zzz inconnue").Ok, "zone inconnue : erreur");

        sw.Restart();
        Ask(catalog, new TestCharacter(), "autour", "Forêt centrale");
        Expect.That(sw.ElapsedMilliseconds < 1000, $"autour : deuxième appel rapide ({sw.ElapsedMilliseconds} ms)");
    }
}
