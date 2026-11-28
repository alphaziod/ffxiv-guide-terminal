// Quests gated by learned mounts (server check, not in the sheets): Kirin's quest.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class MountQuestModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var mounts = CollectionCatalog.For(catalog).Kinds.First(kind => kind.Key == "montures").Entries;
        foreach (var (quest, names) in QuestAvailability.MountGatedQuests)
        {
            Expect.That(catalog.Sheet<Quest>().GetRowOrDefault(quest) is { Name.IsEmpty: false }, $"quête {quest} présente");
            foreach (var name in names)
                Expect.That(mounts.Any(mount => mount.Name == name && mount.Items.Length > 0), $"monture « {name} » trouvée avec son objet");
        }
        // Unread mounts (test character): never "accessible" without saying it.
        var access = new QuestAvailability(catalog, new TestCharacter()).Check(catalog.Sheet<Quest>().GetRow(65968));
        Expect.That(access.Unknowns.Any(text => text.Contains("montures à posséder")), "état des montures non lu : dit");
        Console.WriteLine("Quêtes à montures : vérifications OK.");
    }
}
