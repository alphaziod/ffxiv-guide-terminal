// Tests of `reliques`: stages derived from the owned or worn weapons, remaining steps and materials.

using GuideFFXIVTerminal;

internal static class ReliquesModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var index = new ReliquesModule.RelicIndex(catalog);
        Expect.That(index.Series.Count >= 4, "reliques : séries trouvées dans les données : " + index.Series.Count);
        Expect.That(index.Series.Any(series => series.Steps.Count > 0 && series.Expansion == "Heavensward"), "reliques : une série d’Heavensward avec des étapes d’arme");
        var anima = index.Series.First(series => series.Name == "Armes anima");
        var paladin = index.Jobs.Values.First(job => job.Name.ExtractText() == "paladin");
        Expect.That(anima.Steps.Count >= 5 && anima.Steps.All(step => step.WeaponsByJob.ContainsKey(paladin.RowId)), "reliques : chaque étape anima donne une arme de paladin");
        var stageTwoWeapon = anima.Steps[2].WeaponsByJob[paladin.RowId][0];

        // Holding the third-step weapon: the paladin is at stage 3, the others are not started.
        var held = new InventorySnapshot([new SpaceStack(stageTwoWeapon, 1, false, "arsenal")], null);
        var character = new TestCharacter { ModuleData = held };
        var all = Expect.Show(Expect.Run(catalog, character, "reliques", "heavensward"), "reliques heavensward");
        Expect.That(all.Ok && all.Lines.Any(line => line.StartsWith("Armes anima (Heavensward)") && line.Contains("1/") && line.Contains("jobs commencés")), "reliques : un seul job commencé : " + Expect.Text(all));
        Expect.That(all.Lines.Any(line => line.StartsWith("  paladin : étape 3/") && line.Contains($"« {anima.Steps[2].Name} »")), "reliques : paladin à l’étape 3 : " + Expect.Text(all));
        Expect.That(all.Lines.Any(line => line.StartsWith("Limites :")), "reliques : limites annoncées");

        var detail = Expect.Show(Expect.Run(catalog, character, "reliques", "paladin"), "reliques paladin");
        Expect.That(detail.Lines.Any(line => line.StartsWith("  paladin : étape 3/")) && detail.Lines.Any(line => line.StartsWith("    4. « ") || line.StartsWith("    4. «")), "reliques paladin : étapes restantes à partir de la 4e : " + Expect.Text(detail));
        Expect.That(detail.Data is not null, "reliques : Data");

        // The worn weapon counts too.
        var worn = Expect.Run(catalog, new TestCharacter(), "reliques", "heavensward");
        Expect.That(worn.Lines[0].StartsWith("Armes possédées : non lues"), "reliques : armes non lues sans inventaire : " + Expect.Text(worn));
        Expect.That(!Expect.Run(catalog, character, "reliques", "zzzz").Ok, "reliques : requête inconnue refusée");
        Console.WriteLine("Module reliques : vérifications réussies.");
    }
}
