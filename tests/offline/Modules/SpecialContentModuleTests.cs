// eureka / bozja / croissant / ile / cosmique, evenements and logement.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class SpecialContentModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var key = "spec000000000001";
        var reading = new SpecialReading { Time = new DateTimeOffset(2026, 11, 1, 20, 0, 0, TimeSpan.Zero), Values = [["Niveau élémentaire", "35"]] };
        var inside = new TestCharacter { Key = key, ModuleData = new SpecialSnapshot(41, reading, []) };
        var reply = Expect.Run(catalog, inside, "eureka", now: new DateTimeOffset(2026, 11, 1, 20, 5, 0, TimeSpan.Zero));
        var text = Expect.Text(reply);
        Expect.That(reply.Ok && text.Contains("Eurêka Anemos") && text.Contains("Niveau élémentaire : 35") && text.Contains("détecté"),
            "dans Eurêka, la progression est lue : " + text);

        var outside = new TestCharacter { Key = key, ModuleData = new SpecialSnapshot(0, null, []) };
        reply = Expect.Run(catalog, outside, "eureka", now: new DateTimeOffset(2026, 11, 3, 20, 0, 0, TimeSpan.Zero));
        text = Expect.Text(reply);
        Expect.That(text.Contains("en cache") && text.Contains("Niveau élémentaire : 35"), "hors d’Eurêka, la valeur relevée est montrée avec sa date : " + text);

        reply = Expect.Run(catalog, outside, "croissant");
        text = Expect.Text(reply);
        Expect.That(text.Contains("non lu") && text.Contains("Île de Lunule"), "sans relevé, le croissant dit comment le lire : " + text);
        var other = new TestCharacter { Key = "spec000000000002", ModuleData = new SpecialSnapshot(0, null, []) };
        Expect.That(Expect.Text(Expect.Run(catalog, other, "eureka")).Contains("non lu"), "le cache d’un personnage ne sert pas à un autre");

        // Seasonal events: any festival that has quests in the sheets.
        var festivalQuest = catalog.Sheet<Quest>().First(quest => quest.Festival.RowId != 0 && !quest.Name.IsEmpty);
        var festive = new TestCharacter { ModuleData = new SpecialSnapshot(0, null, [((ushort)festivalQuest.Festival.RowId, 0)]) };
        reply = Expect.Run(catalog, festive, "evenements");
        text = Expect.Text(reply);
        Expect.That(reply.Ok && text.Contains("actifs : 1") && text.Contains(festivalQuest.Name.ExtractText()), "un événement actif liste ses quêtes : " + text);
        reply = Expect.Run(catalog, new TestCharacter { ModuleData = new SpecialSnapshot(0, null, []) }, "evenements");
        Expect.That(reply.Lines[0].StartsWith("Aucune fête saisonnière active"), "sans événement actif, la réponse le dit");
        // A festival is active but no quest is tied to it (collaborations): said plainly, with its id for diagnosis.
        reply = Expect.Run(catalog, new TestCharacter { ModuleData = new SpecialSnapshot(0, null, [((ushort)999, 1)]) }, "evenements");
        Expect.That(reply.Lines[0].Contains("1 fête(s) active(s)") && reply.Lines[0].Contains("999"), "une fête active sans quête est signalée : " + Expect.Text(reply));

        // Housing, without network.
        var saved = HousingModule.Fetch;
        try
        {
            HousingModule.Fetch = _ => """
                {"id":33,"name":"Twintania","districts":[{"id":339,"name":"Mist","open_plots":[
                  {"ward_number":0,"plot_number":14,"size":2,"price":40000000,"purchase_system":5,"lotto_entries":3,"lotto_phase":1,
                   "lotto_phase_until":1795900000,"last_updated_time":1795640000}]}]}
                """;
            var housing = new TestCharacter { HomeWorld = 33 };
            reply = Expect.Run(catalog, housing, "logement", now: DateTimeOffset.FromUnixTimeSeconds(1795650000));
            text = Expect.Text(reply);
            Expect.That(reply.Ok && text.Contains("secteur 1, parcelle 15") && text.Contains("grande") && text.Contains(Gil.Format(40_000_000))
                && text.Contains("inscriptions ouvertes") && text.Contains("particuliers") && text.Contains("PaissaDB"),
                "le logement lit PaissaDB (numérotation du jeu, prix, phase) : " + text);
            HousingModule.Fetch = _ => null;
            reply = Expect.Run(catalog, new TestCharacter { HomeWorld = 34 }, "logement");
            Expect.That(!reply.Ok && Expect.Text(reply).Contains("ne répond pas"), "PaissaDB indisponible est signalé");
        }
        finally
        {
            HousingModule.Fetch = saved;
        }
        Console.WriteLine("Contenus spéciaux, événements et logement : 9 vérifications OK.");
    }
}
