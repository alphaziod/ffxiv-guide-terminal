// The in-game "Scanner" button: a small window shown while the inventory, the armoury chest, the saddlebag or an
// NPC shop is open. A click asks for the same `nettoyage` simulation as the terminal (a request file in the bridge
// folder, answered by the usual listener), so the colours follow without leaving the game. Nothing is ever sold.

using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GuideFFXIVTerminal;

internal sealed unsafe class ScanButton(IGameGui gui, string requests)
{
    private static readonly string[] Windows = ["Inventory", "InventoryLarge", "InventoryExpansion", "ArmouryBoard", "InventoryBuddy", "Shop", "ShopExchangeItem"];
    private DateTime asked;

    internal void Draw()
    {
        if (!Windows.Any(Visible))
            return;
        ImGui.SetNextWindowPos(new Vector2(40, 220), ImGuiCond.FirstUseEver);
        if (ImGui.Begin(Loc.T("Nettoyage") + "###GuideFFXIVScan", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar))
        {
            var scanned = new DateTime(Interlocked.Read(ref HighlightPlan.ScannedAt), DateTimeKind.Utc);
            var waiting = asked > scanned && DateTime.UtcNow - asked < TimeSpan.FromSeconds(30);
            if (ImGui.Button(waiting ? Loc.T("Analyse en cours…") : Loc.T("Scanner : quoi vendre ?")) && !waiting)
                Ask("");
            var plan = HighlightPlan.Current;
            if (plan is null)
                ImGui.TextUnformatted(scanned.Ticks == 0 ? Loc.T("Pas encore scanné.") : Loc.T("Couleurs coupées."));
            else
            {
                var red = plan.Values.Count(value => value is Highlight.Sell or Highlight.Seals);
                var yellow = plan.Values.Count(value => value == Highlight.Check);
                ImGui.TextColored(new Vector4(1f, 0.45f, 0.45f, 1f), Loc.F("{0} à virer (rouge)", red));
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(1f, 0.85f, 0.35f, 1f), Loc.F("{0} à vérifier (jaune)", yellow));
                var age = DateTime.UtcNow - scanned;
                ImGui.TextUnformatted(age.TotalMinutes < 1 ? Loc.T("Scanné à l’instant · rien n’est vendu") : Loc.F("Scanné il y a {0} min · rien n’est vendu", (int)age.TotalMinutes));
            }
            if (ImGui.SmallButton(plan is null ? Loc.T("Afficher les couleurs") : Loc.T("Masquer les couleurs")))
                Ask(plan is null ? "surbrillance oui" : "surbrillance non", then: plan is null);
        }
        ImGui.End();
    }

    private bool Visible(string name)
    {
        var addon = (AtkUnitBase*)gui.GetAddonByName(name).Address;
        return addon is not null && addon->IsVisible;
    }

    /// <summary>Drops a `nettoyage` request in the bridge folder (same format as the terminal); optionally a scan after.</summary>
    private void Ask(string query, bool then = false)
    {
        asked = DateTime.UtcNow;
        Write(query);
        if (query.Length > 0 && then)
            Write("");
    }

    private void Write(string query)
    {
        try
        {
            var name = Guid.NewGuid().ToString("N");
            var body = JsonSerializer.Serialize(new { version = 1, mode = "nettoyage", query, fuseau = TimeZoneInfo.Local.Id });
            var temporary = Path.Combine(requests, name + ".tmp");
            File.WriteAllText(temporary, body);
            File.Move(temporary, Path.Combine(requests, name + ".json"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The next click tries again; nothing else depends on it.
        }
    }
}
