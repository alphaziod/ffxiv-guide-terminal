// Text guarantee for the `objet` fiche: GFT_DUMP_OBJETS=file writes every text line of a fixed set of items.
// Taken on main and on the branch, the two dumps must be identical (the structured data only adds fields).
// Standalone on purpose: it compiles on both sides.

using GuideFFXIVTerminal;

internal static class ObjetTextDumpModuleTests
{
    internal static readonly string[] Items = ["5106", "5352", "Minerai de cuivre", "40090", "40110", "40111", "41679", "50978", "51000", "28", "20", "Épée bâtarde radieuse", "Potion", "17836"];

    internal static void Run(GameCatalog catalog)
    {
        if (Environment.GetEnvironmentVariable("GFT_DUMP_OBJETS") is not { Length: > 0 } path)
            return;
        var character = new TestCharacter();
        File.WriteAllLines(path, Items.SelectMany(item =>
        {
            var reply = Expect.Run(catalog, character, "objet", item);
            return reply.Lines.Select(line => $"[{item}|{reply.Ok}] {line}").Prepend($"## {item} ok={reply.Ok} lines={reply.Lines.Count}");
        }));
    }
}
