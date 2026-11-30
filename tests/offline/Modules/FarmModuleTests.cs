// `farm`: duty search by name (four languages), "obtained = now - start", seal total, start / state / stop without the game.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class FarmModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        // Search: "doma" finds Doma Castle (ContentFinderCondition), in French, English and with the accents dropped.
        var found = FarmModule.FindDuties(catalog, "doma");
        Expect.That(found.Length > 0, "farm : « doma » trouve au moins une mission");
        var duty = FarmModule.Choose(catalog, "doma");
        Expect.That(duty is not null && duty.Name.EndsWith("Château de Doma", StringComparison.Ordinal) && duty.ContentType == 2,
            "farm : « doma » désigne le donjon Château de Doma : " + string.Join(" | ", found.Select(d => $"{d.Name}#{d.Id}")));
        Expect.That(FarmModule.Choose(catalog, "doma castle")?.Id == duty!.Id && FarmModule.Choose(catalog, "CHATEAU de doma")?.Id == duty.Id,
            "farm : le nom anglais et le nom sans accents trouvent la même mission");
        var row = catalog.Sheet<ContentFinderCondition>().GetRow(duty.Id);
        Expect.That(row.Name.ExtractText() == duty.Name, "farm : l’identifiant est bien celui de la feuille ContentFinderCondition");
        Expect.That(FarmModule.FindDuties(catalog, "zzzzqqq").Length == 0, "farm : un nom inconnu ne trouve rien");

        // Pont farmgils → farm : les identifiants affichés par farmgils démarrent un vrai plan.
        var alea = FarmPlans.Find(catalog, "alea");
        Expect.That(alea is { Compteur: FarmCompteur.Gils } && alea.Etapes is { Count: >= 3 }, "farm : « alea » (farmgils) est un plan de gils avec ses étapes");
        var craft = FarmPlans.Find(catalog, "craft-5057");   // 5057 = lingot de fer (objet d'artisanat ordinaire)
        Expect.That(craft is { Compteur: FarmCompteur.Gils } && craft.Ouverture.Type == FarmOuvertureType.Recette && craft.ObjetsCibles is [5057],
            "farm : « craft-<objet> » ouvre la recette de cet objet et le cible : " + craft);
        Expect.That(FarmPlans.Find(catalog, "recolte-5106")?.Ouverture.Type == FarmOuvertureType.Recolte, "farm : « recolte-<objet> » ouvre le carnet de récolte");
        Expect.That(FarmPlans.Find(catalog, "craft-999999999") is null, "farm : un objet inexistant ne donne pas de plan");
        // Sceaux : tout le set livrable du donjon (niveau ≤ donjon + 5), même ramassé avant le départ ; jamais le haut niveau ni ce qui est porté.
        var seals = NettoyageModule.SealsByLevel(catalog.Sheet<GCSupplyDutyReward>());
        var itemSheet = catalog.Sheet<Item>();
        var low = itemSheet.First(row => row.LevelEquip is >= 55 and <= 61 && NettoyageModule.ExpertSeals(row, seals) is not null);
        var high = itemSheet.First(row => row.LevelEquip == 100 && NettoyageModule.ExpertSeals(row, seals) is not null);
        var worn = itemSheet.First(row => row.RowId != low.RowId && row.LevelEquip is >= 55 and <= 61 && NettoyageModule.ExpertSeals(row, seals) is not null);
        var sealSession = new FarmSession(241, "Château de Doma", DateTimeOffset.UnixEpoch, "fr", [new FarmStack(low.RowId, false, 1)]);
        var held = new[] { new FarmStack(low.RowId, false, 1), new FarmStack(high.RowId, false, 1) };
        var counted = FarmCalc.Candidates(sealSession, held, new HashSet<uint> { worn.RowId }, id => itemSheet.GetRowOrDefault(id), seals,
            FarmCalc.DutyLevel(catalog, sealSession));
        Expect.That(counted.Any(stack => stack.Item == low.RowId), "farm sceaux : une pièce du niveau du donjon déjà là au départ est comptée");
        Expect.That(counted.All(stack => stack.Item != high.RowId), "farm sceaux : l'équipement niveau 100 n'est jamais proposé");
        Expect.That(counted.All(stack => stack.Item != worn.RowId), "farm sceaux : ce qui est porté (hors des sacs) n'est jamais proposé");
        // Un 2e exemplaire non porté d'une pièce portée est en trop : il peut partir (comparaison par emplacement, pas par id).
        var spare = FarmCalc.Candidates(sealSession, [.. held, new FarmStack(worn.RowId, false, 1)], new HashSet<uint> { worn.RowId }, id => itemSheet.GetRowOrDefault(id), seals,
            FarmCalc.DutyLevel(catalog, sealSession));
        Expect.That(spare.Any(stack => stack.Item == worn.RowId && stack.Quantity == 1), "farm sceaux : un exemplaire de trop d'une pièce portée est proposé");
        // Pièces des sets d'équipement : un exemplaire reste, le surplus peut partir.
        var inSet = new HashSet<uint> { low.RowId };
        var onlyOne = FarmCalc.Candidates(sealSession, held, new HashSet<uint>(), id => itemSheet.GetRowOrDefault(id), seals, FarmCalc.DutyLevel(catalog, sealSession), inSet);
        Expect.That(onlyOne.All(stack => stack.Item != low.RowId), "farm sceaux : l'unique exemplaire d'une pièce d'un set n'est pas proposé");
        var two = FarmCalc.Candidates(sealSession, [new FarmStack(low.RowId, false, 2)], new HashSet<uint>(), id => itemSheet.GetRowOrDefault(id), seals, FarmCalc.DutyLevel(catalog, sealSession), inSet);
        Expect.That(two.Any(stack => stack.Item == low.RowId && stack.Quantity == 1), "farm sceaux : le 2e exemplaire d'une pièce d'un set est proposé");
        var wornSet = FarmCalc.Candidates(sealSession, held, new HashSet<uint> { low.RowId }, id => itemSheet.GetRowOrDefault(id), seals, FarmCalc.DutyLevel(catalog, sealSession), inSet);
        Expect.That(wornSet.Any(stack => stack.Item == low.RowId), "farm sceaux : la pièce du set est portée, l'exemplaire des sacs est en trop");

        // Reprise : le nom (localisé) du plan ne compte pas, seulement le plan et le donjon.
        const string resumeKey = "farm000000000009";
        var resumer = new TestCharacter { Key = resumeKey, Holdings = [new InventoryStack(low.RowId, 1, false, "sacs")] };
        Expect.Run(catalog, resumer, "farmdonjon", "doma");
        FarmStore.Put(resumeKey, FarmStore.Get(resumeKey, null)! with { DutyName = "Doma Castle" }, null);
        Expect.That(Expect.Text(Expect.Run(catalog, resumer, "farmdonjon", "doma")).Contains("déjà en cours"), "farm : la reprise ignore le nom localisé");
        Expect.Run(catalog, resumer, "farmdonjon", "stop");

        // Expiration : 6 h sans changement ou nouveau jour de jeu ; la session disparaît au rechargement.
        var t0 = new DateTimeOffset(2026, 11, 29, 16, 0, 0, TimeSpan.Zero);
        var live = new FarmSession(1, "x", t0, "fr", [], LastChanged: t0, DayStart: FarmCalc.DayStart(t0));
        Expect.That(!FarmCalc.Expired(live, t0.AddHours(5)), "farm : 5 h plus tard le même jour de jeu, la session vit");
        Expect.That(FarmCalc.Expired(live with { LastChanged = t0 }, t0.AddHours(6).AddMinutes(1)), "farm : 6 h sans changement : expirée");
        Expect.That(!FarmCalc.Expired(live with { LastChanged = t0.AddHours(5) }, t0.AddHours(8)), "farm : un changement récent repousse l'expiration");
        Expect.That(FarmCalc.Expired(live with { LastChanged = t0.AddHours(22) }, t0.AddHours(23)), "farm : le reset quotidien (15 h UTC) termine la session");
        const string expKey = "farm000000000010";
        FarmStore.Put(expKey, live, null);
        Expect.That(FarmStore.GetActive(expKey, null, t0.AddHours(7), out var wasExpired) is null && wasExpired && FarmStore.Get(expKey, null) is null,
            "farm : une session expirée est supprimée au rechargement");

        // Sceaux gagnés : seulement les hausses du solde (dépenser ne retire rien).
        var sealed0 = new FarmSession(1, "x", t0, "fr", [], SealItem: 20, SealStart: 1000, SealLast: 1000);
        var up = FarmCalc.AdvanceSeals(sealed0, 1400);
        var spent = FarmCalc.AdvanceSeals(up, 300);
        var again = FarmCalc.AdvanceSeals(spent, 800);
        Expect.That(up.SealEarned == 400 && spent.SealEarned == 400 && again.SealEarned == 900,
            $"farm : sceaux gagnés = hausses seulement ({up.SealEarned}/{spent.SealEarned}/{again.SealEarned})");

        // Prix : gardés par objet 30 min, sans tout effacer.
        var clock = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        FarmStore.Clock = () => clock;
        try
        {
            FarmStore.SetPrices(new Dictionary<(uint, bool), double> { [(7001, false)] = 10 });
            clock = clock.AddMinutes(20);
            FarmStore.SetPrices(new Dictionary<(uint, bool), double> { [(7002, false)] = 20 });
            Expect.That(FarmStore.Price(7001, false) == 10 && FarmStore.Price(7002, false) == 20, "farm : un nouveau relevé n'efface pas les autres prix");
            clock = clock.AddMinutes(15);
            Expect.That(FarmStore.Price(7001, false) is null && FarmStore.Price(7002, false) == 20, "farm : un prix expire après 30 min");
        }
        finally
        {
            FarmStore.Clock = () => DateTimeOffset.UtcNow;
        }

        Expect.That(FarmCalc.DutyLevel(catalog, sealSession) >= 50, "farm sceaux : niveau du Château de Doma lu dans la feuille");

        // Menu Farm : seulement l'illimité (Doma, ALÉA, butin sans synchro, arbitrage, craft/récolte), pas les activités limitées.
        Expect.That(FarmPlans.Find(catalog, "doma")!.Illimite && alea!.Illimite && craft!.Illimite, "farm : Doma, ALÉA et craft sont illimités");
        Expect.That(FarmPlans.Find(catalog, "roulettes") is { Illimite: false } && FarmPlans.Find(catalog, "mandats") is { Illimite: false },
            "farm : missions aléatoires et mandats (limités) ne sont pas dans le menu illimité");

        // Obtained = current - start (never negative, per item and quality, worn items left out).
        FarmStack[] start = [new(100, false, 3), new(200, false, 1), new(300, true, 2)];
        FarmStack[] now = [new(100, false, 5), new(200, false, 1), new(300, true, 1), new(300, false, 2), new(400, false, 1)];
        var gained = FarmCalc.Gained(start, now);
        Expect.That(gained.SequenceEqual([new(100, false, 2), new(300, false, 2), new(400, false, 1)]),
            "farm : obtenus = actuel − départ : " + string.Join(" ", gained));
        Expect.That(FarmCalc.Gained(start, now, new HashSet<uint> { 400 }).All(stack => stack.Item != 400), "farm : un objet porté n’est pas compté");

        // Seals on an example: the same rule as `nettoyage` (green or blue gear that the expert delivery pays).
        var items = catalog.Sheet<Item>();
        var byLevel = NettoyageModule.SealsByLevel(catalog.Sheet<GCSupplyDutyReward>());
        var paid = items.Where(item => !item.Name.IsEmpty && NettoyageModule.ExpertSeals(item, byLevel) is > 0).Take(2).ToArray();
        var plain = items.First(item => !item.Name.IsEmpty && item.EquipSlotCategory.RowId == 0 && item.PriceLow > 0 && item.Rarity < 4 && !item.IsIndisposable);
        var report = FarmCalc.Report([new(paid[0].RowId, false, 2), new(paid[1].RowId, true, 1), new(plain.RowId, false, 3)], id => items.GetRowOrDefault(id), byLevel);
        var expected = NettoyageModule.ExpertSeals(paid[0], byLevel)!.Value * 2 + NettoyageModule.ExpertSeals(paid[1], byLevel)!.Value;
        Expect.That(report.Seals == expected && report.SealItems == 3 && report.SellItems == 3 && report.Items == 6,
            $"farm : total de sceaux {report.Seals} attendu {expected} ; objets {report.Items}");
        var plan = report.Plan();
        Expect.That(plan.Count == 3 && plan[(paid[0].RowId, false)] == Highlight.Seals && plan[(plain.RowId, false)] == Highlight.Sell,
            "farm : surbrillance rouge des objets à livrer ou à vendre");

        // Module: start, state, stop (in memory: no folder).
        const string key = "farm000000000001";
        var character = new TestCharacter
        {
            Key = key,
            Holdings = [new InventoryStack(plain.RowId, 1, false, "sacs"), new InventoryStack(paid[0].RowId, 1, false, "servant")],
        };
        var doma = FarmModule.PlanFor(catalog, "doma");
        Expect.That(doma is { Id: "doma", Compteur: FarmCompteur.Sceaux, Ouverture: { Type: FarmOuvertureType.Mission } } && doma.Ouverture.Id == duty.Id && doma.Etapes!.Count > 0,
            "farm : `farm doma` désigne le plan doma (mission " + duty.Id + ", compteur de sceaux, étapes)");
        var started = Expect.Run(catalog, character, "farmdonjon", "doma");
        Expect.That(started.Ok && started.Lines[0].Contains("Château de Doma") && Expect.Text(started).Contains("S’inscrire"), "farm doma démarre : " + Expect.Text(started));
        Expect.That(Expect.Text(started).Contains("Pour aller vite") && started.Lines.Any(line => line.Contains("1. ")), "farm doma affiche les étapes");
        Expect.That(FarmStore.Get(key, null)?.DutyId == duty.Id, "farm : le point de départ est enregistré");
        character.Holdings.AddRange([new InventoryStack(paid[0].RowId, 2, false, "arsenal"), new InventoryStack(plain.RowId, 4, false, "sacs")]);
        var state = Expect.Run(catalog, character, "farmdonjon");
        var twice = FarmCalc.Number(NettoyageModule.ExpertSeals(paid[0], byLevel)!.Value * 2);
        Expect.That(state.Ok && Expect.Text(state).Contains($"{twice} sceaux")
                    && HighlightPlan.Farm?.ContainsKey((paid[0].RowId, false)) == true && HighlightPlan.Farm.ContainsKey((plain.RowId, false)),
            "farm : l’état compte les objets obtenus depuis le départ : " + Expect.Text(state));
        var stopped = Expect.Run(catalog, character, "farmdonjon", "stop");
        Expect.That(stopped.Ok && FarmStore.Get(key, null) is null && HighlightPlan.Farm is null, "farm stop arrête le farm et retire les couleurs");
        Expect.That(Expect.Run(catalog, character, "farmdonjon").Lines[0].Contains("Aucun farm"), "farm : sans farm, l’état le dit");

        // Generic plans: a gil plan counts gils earned + the worth of what was obtained, and only its target items.
        FarmPlans.Register(new FarmPlan("essai-gils", "Essai gils", FarmCompteur.Gils, Ouvrir.Aucune, [plain.RowId], ["Fais une chose.", "Vends le reste."]));
        Expect.That(FarmModule.PlanFor(catalog, "essai-gils")?.Compteur == FarmCompteur.Gils, "farm : un plan enregistré se retrouve par son id");
        var gilKey = "farm000000000002";
        var gilsMan = new TestCharacter { Key = gilKey, Currency = new Dictionary<uint, int> { [1] = 1000 }, Holdings = [new InventoryStack(plain.RowId, 1, false, "sacs")] };
        var gilStart = Expect.Run(catalog, gilsMan, "farmdonjon", "essai-gils");
        Expect.That(gilStart.Ok && Expect.Text(gilStart).Contains("1. Fais une chose.") && FarmStore.Get(gilKey, null)?.GilStart == 1000, "farm essai-gils démarre avec les gils de départ : " + Expect.Text(gilStart));
        gilsMan.Holdings.Add(new InventoryStack(plain.RowId, 3, false, "sacs"));
        gilsMan.Holdings.Add(new InventoryStack(paid[0].RowId, 1, false, "sacs"));   // not a target item: ignored
        var gilsMan2 = new TestCharacter { Key = gilKey, Currency = new Dictionary<uint, int> { [1] = 1500 }, Holdings = gilsMan.Holdings };
        var gilState = Expect.Run(catalog, gilsMan2, "farmdonjon");
        var worth = Math.Round(plain.PriceLow * 3.0);
        Expect.That(gilState.Ok && Expect.Text(gilState).Contains("Gils depuis le départ : +" + FarmCalc.Number((int)(500 + worth))),
            $"farm : gils gagnés = +500 en poche + {worth} d’objets cibles : " + Expect.Text(gilState));
        Expect.Run(catalog, gilsMan2, "farmdonjon", "stop");
    }
}
