// Tests of `inventaire`, the `objet` breakdown and `ventes`: live reading, retainer cache, unread retainers.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class InventaireModuleTests
{
    // Items taken from the real sheets by name, so ids are never guessed.
    private static uint Item(GameCatalog catalog, string name) =>
        catalog.Sheet<Item>().First(item => item.Name.ExtractText() == name).RowId;

    internal static void Run(GameCatalog catalog)
    {
        LocalCache<RetainerCacheFile>.ClearMemory();
        var potion = Item(catalog, "Potion");
        var ether = Item(catalog, "Éther");
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var mine = new List<SpaceStack>
        {
            new(potion, 5, false, "sacs"), new(potion, 3, true, "sacs"), new(potion, 2, false, "sacoche"), new(ether, 1, false, "équipement porté"),
        };
        var retainerOne = new RetainerRead("111", "Aelia", 3, [new RetainerStack(potion, 10, false)], [new RetainerListing(potion, 4, false, 900)]);
        var retainerTwo = new RetainerRead("222", "Bram", 0, null, null);
        var live = new TestCharacter { Key = "inv-live-0000000", ModuleData = new InventorySnapshot(mine, [retainerOne, retainerTwo]) };

        var summary = Expect.Show(Expect.Run(catalog, live, "inventaire", now: now), "inventaire");
        Expect.That(summary.Ok && summary.Lines[0].StartsWith("Inventaire — 5 pile(s) dans 4 espaces"), "inventaire : résumé : " + Expect.Text(summary));
        Expect.That(summary.Lines.Any(line => line.Contains("Bram") && line.Contains("non lu : ouvre l’inventaire de tes servants une fois")), "inventaire : servant non lu signalé");

        var found = Expect.Show(Expect.Run(catalog, live, "inventaire", "potion", now: now), "inventaire potion");
        // Totals: 5 + 3 + 2 in my spaces and 10 at Aelia = 20; the search may also match other "Potion …" items, so check the exact one.
        Expect.That(found.Lines.Any(line => line.Contains($"[#{potion}]") && line.Contains("20")), "inventaire potion : total 20 toutes sources : " + Expect.Text(found));
        Expect.That(found.Lines.Any(line => line.Contains("sacs : 8") && line.Contains("dont 3 HQ")), "inventaire potion : sacs 8 dont 3 HQ");
        Expect.That(found.Lines.Any(line => line.Contains("sacoche : 2")) && found.Lines.Any(line => line.Contains("servant Aelia : 10") && line.Contains("détecté")), "inventaire potion : sacoche et servant");
        var worn = Expect.Run(catalog, live, "inventaire", "éther", now: now);
        Expect.That(worn.Lines.Any(line => line.Contains("équipement porté : 1")), "inventaire éther : équipement porté");
        Expect.That(Expect.Run(catalog, live, "inventaire", "zzzzqqq", now: now).Lines[0].StartsWith("Aucun exemplaire"), "inventaire : objet absent");

        // Later, nothing is open: Aelia comes from the cache with its age.
        var closed = new TestCharacter { Key = "inv-live-0000000", ModuleData = new InventorySnapshot(mine, [retainerOne with { Stacks = null, Listings = null }, retainerTwo]) };
        var later = Expect.Show(Expect.Run(catalog, closed, "inventaire", $"#{potion}", now: now.AddDays(2)), "inventaire (cache)");
        Expect.That(later.Lines.Any(line => line.Contains("servant Aelia : 10") && line.Contains("en cache (relevé il y a 2 j)")), "inventaire : servant en cache avec l’âge : " + Expect.Text(later));
        Expect.That(later.Lines.Any(line => line.Contains("Servants en cache : Aelia")), "inventaire : note de cache");

        // `objet` shows the breakdown line without touching the rest.
        var objet = Expect.Run(catalog, closed, "objet", $"{potion}", now: now.AddDays(2));
        Expect.That(objet.Lines.Any(line => line.StartsWith("Répartition :") && line.Contains("sacs 8") && line.Contains("servant Aelia 10 [en cache (relevé il y a 2 j)]") && line.Contains("servants non lus : Bram")),
            "objet : ligne de répartition : " + Expect.Text(objet));
        Expect.That(objet.Lines.Any(line => line.StartsWith("Inventaire du personnage :")), "objet : ligne existante conservée");
        var plain = Expect.Run(catalog, new TestCharacter { Key = "inv-none-0000000" }, "objet", "Potion");
        Expect.That(!plain.Lines.Any(line => line.StartsWith("Répartition")), "objet : sans lecture ni cache, rien n’est ajouté");

        // ventes
        var sale = Expect.Show(Expect.Run(catalog, closed, "ventes", now: now.AddHours(3)), "ventes (cache, sans marché)");
        Expect.That(sale.Lines[0].Contains("1 annonce(s)") && sale.Lines.Any(line => line.Contains("×4 à 900") && line.Contains("en cache (relevé il y a 3 h)")), "ventes : annonce en cache : " + Expect.Text(sale));
        Expect.That(sale.Lines.Any(line => line.Contains("Bram") && line.Contains("non lu : ouvre la liste de vente du servant une fois")), "ventes : servant sans liste lue");
        var market = new FixedMarket(new() { [(potion, false)] = new(potion, false, 700, 800, 800, 5, null, null, 5, now) }, null);
        var priced = Expect.Show(Expect.Run(catalog, new TestCharacter { Key = "inv-live-0000000", HomeWorld = 33, ModuleData = closed.ModuleData }, "ventes", market: market, now: now.AddHours(3)), "ventes (marché)");
        Expect.That(priced.Lines.Any(line => line.Contains("au-dessus du moins cher") && line.Contains("+200")) && priced.Lines[0].Contains("1 au-dessus du moins cher"), "ventes : prix au-dessus du moins cher signalé : " + Expect.Text(priced));
        Expect.That(priced.Data is not null, "ventes : Data");
        var cheap = new FixedMarket(new() { [(potion, false)] = new(potion, false, 900, 900, 900, 5, null, null, 5, now) }, null);
        var equal = Expect.Run(catalog, new TestCharacter { Key = "inv-live-0000000", HomeWorld = 33, ModuleData = closed.ModuleData }, "ventes", market: cheap, now: now);
        Expect.That(equal.Lines.Any(line => line.Contains("au prix le plus bas du marché")), "ventes : au prix le plus bas");
        var nothing = Expect.Run(catalog, new TestCharacter { Key = "inv-empty-0000000" }, "ventes");
        Expect.That(!nothing.Ok && nothing.Lines[0].Contains("Servants non lus"), "ventes : servants non lus");
        // On disk: written atomically under inventaire/<clé>/servants.json, read back by a later request.
        var directory = Path.Combine(Path.GetTempPath(), "gft-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var disk = new TestCharacter { Key = "inv-disk-0000000", ModuleData = new InventorySnapshot(mine, [retainerOne]) };
            Expect.Run(catalog, disk, "inventaire", "potion", now: now, storage: directory);
            var file = Path.Combine(directory, "inventaire", "inv-disk-0000000", "servants.json");
            Expect.That(File.Exists(file) && !File.Exists(file + ".tmp") && File.ReadAllText(file).Contains("Aelia"), "inventaire : cache écrit sur disque sans fichier temporaire");
            var reopened = new TestCharacter { Key = "inv-disk-0000000", ModuleData = new InventorySnapshot(mine, [retainerOne with { Stacks = null, Listings = null }]) };
            var again = Expect.Run(catalog, reopened, "inventaire", "potion", now: now.AddHours(5), storage: directory);
            Expect.That(again.Lines.Any(line => line.Contains("servant Aelia : 10") && line.Contains("il y a 5 h")), "inventaire : cache relu depuis le disque : " + Expect.Text(again));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
        LocalCache<RetainerCacheFile>.ClearMemory();
        Console.WriteLine("Modules inventaire et ventes : vérifications réussies.");
    }
}
