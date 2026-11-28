// Helpers shared by the module tests (tests/offline/Modules/*ModuleTests.cs).

using GuideFFXIVTerminal;

internal static class Expect
{
    /// <summary>Fails the run with the given French description when the condition is false.</summary>
    internal static void That(bool passed, string name)
    {
        if (!passed)
            throw new Exception(name);
    }

    /// <summary>Joined reply lines, for failure messages.</summary>
    internal static string Text(GuideReply reply) => string.Join(" | ", reply.Lines);

    /// <summary>Runs one request the way the plugin does (one Guide per request).</summary>
    internal static GuideReply Run(GameCatalog catalog, ICharacter character, string mode, string query = "",
        IReadOnlyDictionary<string, string>? options = null, IMarket? market = null, IMapDisplay? map = null,
        DateTimeOffset? now = null, string? storage = null) =>
        new Guide(catalog, character, market, map, new MemoryActivityLog(), now is null ? null : () => now.Value, storage)
            .Run(new GuideRequest(1, mode, query, Fuseau: "Europe/Paris", Options: options));
}
