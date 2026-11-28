// Tests of `mirage`: not read / live / cache, search by name, missing items with their sources, restrictions.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class MirageModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        LocalCache<MirageCacheFile>.ClearMemory();
        var items = catalog.Sheet<Item>();
        var cabinetItem = items.GetRow(catalog.Sheet<Cabinet>().First(row => row.Item.RowId > 0 && items.GetRow(row.Item.RowId).IsGlamorous).Item.RowId);
        // A glamourous item with a unique name that is neither in the cabinet nor owned.
        var cabinetIds = catalog.Sheet<Cabinet>().Where(row => row.Item.RowId > 0 && !items.GetRow(row.Item.RowId).Name.IsEmpty).Select(row => row.Item.RowId).ToHashSet();
        var prismItem = items.First(item => item.IsGlamorous && item.EquipSlotCategory.RowId > 0 && item.LevelEquip >= 50 && !cabinetIds.Contains(item.RowId) && !item.Name.IsEmpty
            && items.Count(other => other.Name.ExtractText() == item.Name.ExtractText()) == 1);
        var absent = items.First(item => item.IsGlamorous && item.EquipSlotCategory.RowId > 0 && item.RowId != prismItem.RowId && !cabinetIds.Contains(item.RowId) && !item.Name.IsEmpty
            && item.EquipRestriction.RowId > 1 && items.Count(other => other.Name.ExtractText() == item.Name.ExtractText()) == 1);
        var cabinetCount = cabinetIds.Count - 1;

        // Nothing loaded and nothing cached: says how to make it readable.
        var unread = Expect.Show(Expect.Run(catalog, new TestCharacter { Key = "mir-none-0000000", ModuleData = new MirageSnapshot(null, null) }, "mirage"), "mirage (non lu)");
        Expect.That(unread.Lines.Any(line => line.Contains("non lu : ouvre le prisme mirage une fois")) && unread.Lines.Any(line => line.Contains("non lu : ouvre le bahut une fois")), "mirage : non lu : " + Expect.Text(unread));
        var unreadSearch = Expect.Run(catalog, new TestCharacter { Key = "mir-none-0000000", ModuleData = new MirageSnapshot(null, null) }, "mirage", prismItem.Name.ExtractText());
        Expect.That(unreadSearch.Lines.Any(line => line.Contains($"[#{prismItem.RowId}]") && line.Contains("source non lue")), "mirage : recherche sans lecture = source non lue : " + Expect.Text(unreadSearch));

        // Live: the prism box holds prismItem (HQ-shifted id), the cabinet holds cabinetItem only.
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var live = new TestCharacter { Key = "mir-live-0000000", ModuleData = new MirageSnapshot([MirageModule.Normalize(prismItem.RowId + 1_000_000)], [cabinetItem.RowId]) };
        var summary = Expect.Show(Expect.Run(catalog, live, "mirage", now: now), "mirage");
        Expect.That(summary.Lines[0] == "Prisme mirage : 1 objet différent · détecté." && summary.Lines[1].StartsWith($"Bahut (armoire) : 1/{cabinetIds.Count} ") && summary.Data is not null, "mirage : résumé prisme et bahut : " + Expect.Text(summary));
        var inPrism = Expect.Show(Expect.Run(catalog, live, "mirage", prismItem.Name.ExtractText(), now: now), "mirage (prisme)");
        Expect.That(inPrism.Lines.Any(line => line.Contains($"[#{prismItem.RowId}]") && line.Contains("disponible") && line.Contains("prisme (détecté)") && line.Contains("niv. ")), "mirage : objet du prisme (id HQ normalisé) : " + Expect.Text(inPrism));
        var inCabinet = Expect.Run(catalog, live, "mirage", cabinetItem.Name.ExtractText(), now: now);
        Expect.That(inCabinet.Lines.Any(line => line.Contains($"[#{cabinetItem.RowId}]") && line.Contains("bahut (détecté)")), "mirage : objet du bahut");

        // Later, nothing is open: the cache answers with its age; an absent item shows its sources with --manquants.
        var closed = new TestCharacter { Key = "mir-live-0000000", ModuleData = new MirageSnapshot(null, null) };
        var cached = Expect.Show(Expect.Run(catalog, closed, "mirage", absent.Name.ExtractText(), new Dictionary<string, string> { ["manquants"] = "true" }, now: now.AddDays(3)), "mirage --manquants (cache)");
        Expect.That(cached.Lines[0].Contains("en cache (relevé il y a 3 j)"), "mirage : prisme en cache avec l’âge");
        Expect.That(cached.Lines.Any(line => line.Contains($"[#{absent.RowId}]") && line.Contains("absent")), "mirage --manquants : objet absent listé : " + Expect.Text(cached));
        Expect.That(!cached.Lines.Any(line => line.Contains($"[#{prismItem.RowId}]") && line.Contains("disponible")), "mirage --manquants : ne liste pas ce qui est possédé");
        var cachedPrism = Expect.Run(catalog, closed, "mirage", prismItem.Name.ExtractText(), now: now.AddDays(3));
        Expect.That(cachedPrism.Lines.Any(line => line.Contains($"[#{prismItem.RowId}]") && line.Contains("prisme (en cache (relevé il y a 3 j))")), "mirage : objet du prisme depuis le cache");

        // Cabinet gaps: no text with --manquants.
        var gaps = Expect.Show(Expect.Run(catalog, live, "mirage", "", new Dictionary<string, string> { ["manquants"] = "true" }, now: now), "mirage --manquants");
        Expect.That(gaps.Lines.Any(line => line.StartsWith($"Bahut : {cabinetCount} objet(s)")) && gaps.Lines.Count > 20, "mirage : manquants du bahut = total − 1 : " + Expect.Text(gaps)[..300]);
        Expect.That(Expect.Run(catalog, live, "mirage", "zzzqqq", now: now).Lines.Last().StartsWith("Aucune apparence"), "mirage : aucune apparence");
        LocalCache<MirageCacheFile>.ClearMemory();
        Console.WriteLine("Module mirage : vérifications réussies.");
    }
}
