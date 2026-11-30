// Colour plans: bound to the character, `nettoyage` plan expires, an empty farm plan never hides it.

using GuideFFXIVTerminal;

internal static class HighlightPlanModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        IReadOnlyDictionary<(uint, bool), Highlight> Plan(uint item) => new Dictionary<(uint, bool), Highlight> { [(item, false)] = Highlight.Sell };
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        HighlightPlan.Clock = () => now;
        try
        {
            HighlightPlan.Requester.Value = "aaaa";
            HighlightPlan.Current = Plan(1);
            Interlocked.Exchange(ref HighlightPlan.ScannedAt, now.Ticks);
            HighlightPlan.Requester.Value = null;

            HighlightPlan.Connected = "aaaa";
            Expect.That(HighlightPlan.Effective?.ContainsKey((1, false)) == true, "surbrillance : le plan du personnage connecté est coloré");
            HighlightPlan.Connected = "bbbb";
            Expect.That(HighlightPlan.Effective is null, "surbrillance : le plan d'un autre personnage ne colore rien");
            HighlightPlan.Connected = "aaaa";

            // An empty farm plan never hides the `nettoyage` one.
            HighlightPlan.Farm = new Dictionary<(uint, bool), Highlight>();
            Expect.That(HighlightPlan.Effective?.ContainsKey((1, false)) == true, "surbrillance : un plan farm vide laisse voir le plan de nettoyage");
            HighlightPlan.Requester.Value = "aaaa";
            HighlightPlan.Farm = Plan(2);
            HighlightPlan.Requester.Value = null;
            Expect.That(HighlightPlan.Effective?.ContainsKey((2, false)) == true, "surbrillance : un plan farm rempli passe devant");
            HighlightPlan.Connected = "bbbb";
            Expect.That(HighlightPlan.Effective is null, "surbrillance : le plan farm d'un autre personnage ne colore rien");
            HighlightPlan.Connected = "aaaa";
            HighlightPlan.Farm = null;

            now = now.AddMinutes(31);
            Expect.That(HighlightPlan.Effective is null, "surbrillance : le plan de nettoyage expire 30 min après le relevé");
        }
        finally
        {
            HighlightPlan.Clock = () => DateTime.UtcNow;
            HighlightPlan.Current = null;
            HighlightPlan.Farm = null;
            HighlightPlan.Connected = null;
            Interlocked.Exchange(ref HighlightPlan.ScannedAt, 0);
        }
    }
}
