// Tests of the enriched `objet` data, of `equipement` and of `monnaie`: shop exchanges paid in tomestones,
// gear upgrades, ownership (null when not read, never 0 by default), wallet shortfalls, average item level.
// The `objet` text lines are guarded separately by ObjetTextDumpModuleTests (dump compared with main).

using System.Text.Json;
using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class ObjetsModuleTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private const uint Poetics = 28, SealLimsa = 20;
    private const uint Weapon660 = 40090, Weapon660Upgraded = 41679, TwoHandedWeapon660 = 40092, Head660 = 40110, Body660 = 40111;

    private static JsonElement Json(GuideReply reply) => JsonSerializer.SerializeToElement(reply.Data, Web);

    private static ActivitySnapshot Wallet(params (uint Item, int Amount)[] held) => new() { Currencies = held.ToDictionary(entry => entry.Item, entry => entry.Amount) };

    internal static void Run(GameCatalog catalog)
    {
        var none = new TestCharacter();
        var items = catalog.Sheet<Item>();

        // ── objet: sheet facts of a plain item (copper ore) ─────────────────────
        var ore = Expect.Run(catalog, none, "objet", "5106");
        var oreData = Json(ore);
        Expect.That(ore.Ok && oreData.GetProperty("rarete").GetInt32() == 1 && oreData.GetProperty("categorie").GetString() is { Length: > 0 },
            "objet 5106 : rareté et catégorie");
        Expect.That(oreData.GetProperty("niveauRequis").ValueKind == JsonValueKind.Null && oreData.GetProperty("materia").ValueKind == JsonValueKind.Null
            && oreData.GetProperty("stats").GetArrayLength() == 0, "objet 5106 : pas de niveau requis, de matéria ni de stats pour un matériau");
        Expect.That(oreData.GetProperty("commerce").GetProperty("echangeable").GetBoolean() && oreData.GetProperty("commerce").GetProperty("vendablePnj").GetBoolean(),
            "objet 5106 : commerce");
        var uses = oreData.GetProperty("utilisations");
        Expect.That(uses.GetArrayLength() > 0 && uses[0].GetProperty("recette").GetUInt32() > 0 && uses[0].GetProperty("resultat").GetProperty("nom").GetString() is { Length: > 0 }
            && uses[0].GetProperty("metier").GetString() is { Length: > 0 } && uses[0].GetProperty("niveau").GetInt32() > 0, "objet 5106 : utilisations (recettes)");
        Expect.That(oreData.GetProperty("inventaire").GetInt32() == 0 && oreData.GetProperty("sources").GetArrayLength() > 0, "objet 5106 : champs existants conservés");

        // ── objet: a piece of gear bought with poetics ──────────────────────────
        var weapon = Expect.Show(Expect.Run(catalog, none, "objet", Weapon660.ToString()), "objet 40090");
        var weaponData = Json(weapon);
        Expect.That(weaponData.GetProperty("niveauObjet").GetInt32() == 660 && weaponData.GetProperty("niveauRequis").GetInt32() == 90
            && weaponData.GetProperty("jobs").GetString() == "GLA PLD" && weaponData.GetProperty("materia").GetProperty("emplacements").GetInt32() == 2,
            "objet 40090 : niveaux, jobs, matéria");
        var stats = weaponData.GetProperty("stats").EnumerateArray().ToArray();
        Expect.That(stats.Any(stat => stat.GetProperty("nom").GetString() == "Dégâts physiques" && stat.GetProperty("valeur").GetInt32() == items.GetRow(Weapon660).DamagePhys)
            && stats.Length >= 4 && stats.All(stat => stat.GetProperty("valeurHq").ValueKind == JsonValueKind.Null), "objet 40090 : stats, pas de HQ sur un objet sans HQ");
        var exchanges = weaponData.GetProperty("echanges").EnumerateArray().ToArray();
        var tomestoneShop = exchanges.Single(exchange => exchange.GetProperty("cout").GetArrayLength() == 1 && exchange.GetProperty("cout")[0].GetProperty("id").GetUInt32() == Poetics
            && exchange.GetProperty("cout")[0].GetProperty("quantite").GetInt32() == 600);
        Expect.That(tomestoneShop.GetProperty("pnj").GetString() == "commise de l'Agora" && tomestoneShop.GetProperty("zone").GetString() == "Vieille Sharlayan"
            && tomestoneShop.GetProperty("x").ValueKind == JsonValueKind.Number && tomestoneShop.GetProperty("etherite").GetString() is { Length: > 0 }, "objet 40090 : mémoquartz 600, PNJ localisé");
        Expect.That(tomestoneShop.GetProperty("cout")[0].GetProperty("possede").ValueKind == JsonValueKind.Null && tomestoneShop.GetProperty("assez").ValueKind == JsonValueKind.Null
            && tomestoneShop.GetProperty("manque").GetArrayLength() == 0, "objet 40090 : portefeuille non lu → possede/assez null, jamais 0");

        // Seen in game: a worn item showed "Tu possèdes : 0" and its own upgrade cost "tu en as 0", and 360 capped
        // tomestones showed 0. Worn gear and the currency container are now counted.
        var wearing = new TestCharacter { EquippedItems = [Weapon660], Currency = new Dictionary<uint, int> { [Poetics] = 700 } };
        var wornReply = Expect.Show(Expect.Run(catalog, wearing, "objet", Weapon660.ToString()), "objet 40090 porté");
        var wornData = Json(wornReply);
        Expect.That(wornData.GetProperty("possedeTotal").GetInt32() == 1, "objet porté : possedeTotal = 1");
        var paid = wornData.GetProperty("echanges").EnumerateArray().Single(exchange => exchange.GetProperty("cout").GetArrayLength() == 1
            && exchange.GetProperty("cout")[0].GetProperty("id").GetUInt32() == Poetics && exchange.GetProperty("cout")[0].GetProperty("quantite").GetInt32() == 600);
        Expect.That(paid.GetProperty("cout")[0].GetProperty("possede").GetInt32() == 700 && paid.GetProperty("assez").GetBoolean(),
            "mémoquartz lus dans le conteneur de monnaie sans le relevé d’activités : 700, assez");
        var ownUpgrade = wornData.GetProperty("ameliorations").EnumerateArray().First();
        Expect.That(ownUpgrade.GetProperty("cout").EnumerateArray().Single(part => part.GetProperty("id").GetUInt32() == Weapon660).GetProperty("possede").GetInt32() == 1,
            "objet porté : compté dans le coût de sa propre amélioration");
        var capped = ActivityCatalog.LimitedTomestone(catalog);
        Expect.That(capped == 0 || ActivityCatalog.CurrencyItems(catalog).Any(item => item.RowId == capped),
            "le mémoquartz plafonné de la semaine est une monnaie (il manquait à `monnaie`)");
        // The old poetics weapon shop (type 4) costs poetics too, not gil.
        Expect.That(exchanges.Any(exchange => exchange.GetProperty("boutique").GetString()!.Contains("Mémoquartz allagois poétiques (armes") && exchange.GetProperty("cout")[0].GetProperty("id").GetUInt32() == Poetics
            && exchange.GetProperty("cout")[0].GetProperty("quantite").GetInt32() == 430), "objet 40090 : boutique d’armes à 430 mémoquartz poétiques (pas des gils)");

        // Wallet read: shortfall and enough.
        foreach (var (held, enough, missing) in new[] { (150, false, 450), (600, true, 0), (900, true, 0) })
        {
            var rich = new TestCharacter { Snapshot = Wallet((Poetics, held), (1u, 1_000_000)) };
            var line = Json(Expect.Run(catalog, rich, "objet", Weapon660.ToString())).GetProperty("echanges").EnumerateArray()
                .Single(exchange => exchange.GetProperty("cout").GetArrayLength() == 1 && exchange.GetProperty("cout")[0].GetProperty("id").GetUInt32() == Poetics && exchange.GetProperty("cout")[0].GetProperty("quantite").GetInt32() == 600);
            Expect.That(line.GetProperty("cout")[0].GetProperty("possede").GetInt32() == held && line.GetProperty("assez").GetBoolean() == enough
                && (enough ? line.GetProperty("manque").GetArrayLength() == 0 : line.GetProperty("manque")[0].GetProperty("quantite").GetInt32() == missing),
                $"objet 40090 : possédé {held} → assez {enough}, manque {missing}");
        }

        // ── objet: upgrade of gear (shop line that takes the piece and gives a better one) ──
        var upgrades = weaponData.GetProperty("ameliorations").EnumerateArray().ToArray();
        var upgrade = upgrades.Single(entry => entry.GetProperty("resultat").GetProperty("id").GetUInt32() == Weapon660Upgraded);
        Expect.That(upgrade.GetProperty("resultat").GetProperty("niveauObjet").GetInt32() == 665 && upgrade.GetProperty("cout").EnumerateArray().Any(part => part.GetProperty("id").GetUInt32() == Weapon660)
            && upgrade.GetProperty("cout").GetArrayLength() == 3 && upgrade.GetProperty("manque").GetArrayLength() == 3 && upgrade.GetProperty("assez").GetBoolean() == false
            && upgrade.GetProperty("pnj").GetString() == "Khaldeen", "objet 40090 : amélioration vers 41679 (coût, manque, PNJ)");
        Expect.That(upgrade.GetProperty("cout").EnumerateArray().All(part => part.GetProperty("possede").GetInt32() == 0), "objet 40090 : objets du sac lus (0 est une vraie lecture)");

        // ── objet: HQ values of crafted gear ──────────────────────────────────
        var hqItem = items.Where(item => item.EquipSlotCategory.RowId > 0 && item.CanBeHq && !item.Name.IsEmpty && item.BaseParamValueSpecial.Any(value => value > 0)
            && Enumerable.Range(0, item.BaseParam.Count).Any(slot => item.BaseParam[slot].RowId > 0 && Enumerable.Range(0, item.BaseParamSpecial.Count).Any(special => item.BaseParamSpecial[special].RowId == item.BaseParam[slot].RowId)))
            .OrderByDescending(item => item.LevelItem.RowId).First();
        var hqStats = Json(Expect.Run(catalog, none, "objet", hqItem.RowId.ToString())).GetProperty("stats").EnumerateArray().ToArray();
        Expect.That(hqStats.Any(stat => stat.GetProperty("valeurHq").ValueKind == JsonValueKind.Number && stat.GetProperty("valeurHq").GetInt32() > stat.GetProperty("valeur").GetInt32()),
            $"objet {hqItem.RowId} : une stat HQ supérieure à la stat normale");

        // ── monnaie: poetics ─────────────────────────────────────────────────
        var poetic = Expect.Show(Expect.Run(catalog, new TestCharacter { Snapshot = Wallet((Poetics, 700)) }, "monnaie", "Mémoquartz allagois poétique"), "monnaie poétique");
        var poeticData = Json(poetic);
        Expect.That(poetic.Ok && poeticData.GetProperty("id").GetUInt32() == Poetics && poeticData.GetProperty("possede").GetInt32() == 700 && poeticData.GetProperty("plafond").GetInt32() == 2000
            && poeticData.GetProperty("nom").GetString() == "Mémoquartz allagois poétique", "monnaie poétique : id, solde, plafond");
        Expect.That(poeticData.GetProperty("marchands").EnumerateArray().Any(vendor => vendor.GetProperty("pnj").GetString() == "commise de l'Agora" && vendor.GetProperty("zone").GetString() == "Vieille Sharlayan"
            && vendor.GetProperty("etherite").GetString() is { Length: > 0 } && vendor.GetProperty("boutique").GetString() is { Length: > 0 }), "monnaie poétique : marchand localisé");
        var buys = poeticData.GetProperty("echanges").EnumerateArray().ToArray();
        var gear = buys.Single(buy => buy.GetProperty("objet").GetProperty("id").GetUInt32() == Weapon660 && buy.GetProperty("prix").GetInt32() == 430);
        Expect.That(gear.GetProperty("objet").GetProperty("niveauObjet").GetInt32() == 660 && gear.GetProperty("assez").GetBoolean(), "monnaie poétique : l’arme à 430, niveau d’objet 660, assez avec 700");
        Expect.That(buys.All(buy => buy.GetProperty("assez").GetBoolean() == (buy.GetProperty("prix").GetInt32() <= 700)), "monnaie poétique : assez = solde ≥ prix");
        Expect.That(poeticData.GetProperty("echangesTotal").GetInt32() >= buys.Length && poeticData.GetProperty("sources").ValueKind == JsonValueKind.Array, "monnaie poétique : totaux et sources");
        var unread = Json(Expect.Run(catalog, none, "monnaie", Poetics.ToString()));
        Expect.That(unread.GetProperty("possede").ValueKind == JsonValueKind.Null && unread.GetProperty("echanges").EnumerateArray().All(buy => buy.GetProperty("assez").ValueKind == JsonValueKind.Null),
            "monnaie : solde non lu → null, jamais 0");
        var weekly = Json(Expect.Run(catalog, new TestCharacter { Snapshot = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [48] = 300 }, WeeklyTomestones = 120, WeeklyTomestoneLimit = 450, LimitedTomestoneItem = 48 } }, "monnaie", "48"));
        Expect.That(weekly.GetProperty("limiteHebdo").GetInt32() == 450 && weekly.GetProperty("utiliseHebdo").GetInt32() == 120 && weekly.GetProperty("possede").GetInt32() == 300, "monnaie 48 : plafond hebdomadaire");

        // ── monnaie: Grand Company seals ─────────────────────────────────────
        var seals = Expect.Show(Expect.Run(catalog, new TestCharacter { Snapshot = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [SealLimsa] = 4000 }, GrandCompanySealCap = 90_000 } }, "monnaie", "Sceau de compagnie limséen"), "monnaie sceaux");
        var sealData = Json(seals);
        Expect.That(seals.Ok && sealData.GetProperty("possede").GetInt32() == 4000 && sealData.GetProperty("plafond").GetInt32() == 90_000
            && sealData.GetProperty("echanges").GetArrayLength() > 0 && sealData.GetProperty("marchands").GetArrayLength() > 0
            && sealData.GetProperty("marchands").EnumerateArray().Any(vendor => vendor.GetProperty("boutique").GetString()!.Contains("intendant de compagnie")),
            "monnaie sceaux : solde, plafond, intendants, échanges");
        Expect.That(!Expect.Run(catalog, none, "monnaie", "Minerai de cuivre").Ok && !Expect.Run(catalog, none, "monnaie").Ok, "monnaie : objet qui n’est pas une monnaie / requête vide refusés");

        // ── equipement ───────────────────────────────────────────────────────
        Expect.That(!Expect.Run(catalog, none, "equipement").Ok, "equipement : sans lecture du jeu, erreur claire");
        var materiaRow = catalog.Sheet<Materia>().First(row => row.Item.Count > 0 && row.Item[0].RowId > 0 && row.Item[1].RowId > 0);
        var materiaName = items.GetRow(materiaRow.Item[1].RowId).Name.ExtractText();
        var worn = new EquipementSnapshot(
        [
            new WornPiece(0, Weapon660, true, [new WornMateria((ushort)materiaRow.RowId, 1)], 100, 30),
            new WornPiece(2, Head660, false, [], null, null),
            new WornPiece(3, Body660, false, [new WornMateria((ushort)materiaRow.RowId, 1), new WornMateria((ushort)materiaRow.RowId, 1)], 80, 0),
            new WornPiece(13, 4546, false, [], null, null),
        ], 77);
        var gearReply = Expect.Show(Expect.Run(catalog, new TestCharacter { ModuleData = worn }, "equipement"), "equipement");
        var gearData = Json(gearReply);
        // 660 weapon + 660 head + 660 body, divided by the 12 gear slots, rounded down; the soul crystal does not count.
        var expected = (int)(items.GetRow(Weapon660).LevelItem.RowId + items.GetRow(Head660).LevelItem.RowId + items.GetRow(Body660).LevelItem.RowId) / 12;
        Expect.That(gearReply.Ok && gearData.GetProperty("niveauObjetMoyen").GetInt32() == expected && gearData.GetProperty("niveauObjetJeu").GetInt32() == 77
            && gearData.GetProperty("regle").GetString()!.Contains("12") && gearData.GetProperty("pieces").GetArrayLength() == 4, $"equipement : moyenne {expected} (règle, cristal d’âme exclu), 4 pièces lues");
        var pieces = gearData.GetProperty("pieces").EnumerateArray().ToArray();
        var main = pieces.Single(piece => piece.GetProperty("id").GetUInt32() == Weapon660);
        Expect.That(main.GetProperty("emplacement").GetString() == "Arme principale" && main.GetProperty("niveauObjet").GetInt32() == 660 && main.GetProperty("hq").GetBoolean()
            && main.GetProperty("materias").GetArrayLength() == 1 && main.GetProperty("materias")[0].GetString() == materiaName
            && main.GetProperty("emplacementsLibres").GetInt32() == 1, "equipement : arme, HQ, matéria posée, 1 emplacement libre");
        Expect.That(main.GetProperty("ameliorations").EnumerateArray().Any(entry => entry.GetProperty("resultat").GetProperty("id").GetUInt32() == Weapon660Upgraded
            && entry.GetProperty("manque").GetArrayLength() == 2
            && entry.GetProperty("cout").EnumerateArray().Single(part => part.GetProperty("id").GetUInt32() == Weapon660).GetProperty("possede").GetInt32() == 1
            && entry.GetProperty("manque").EnumerateArray().All(part => part.GetProperty("id").GetUInt32() != Weapon660)),
            "equipement : la pièce portée compte comme possédée dans le coût de sa propre amélioration (bug vu en jeu)");
        var body = pieces.Single(piece => piece.GetProperty("id").GetUInt32() == Body660);
        Expect.That(body.GetProperty("materias").GetArrayLength() == 2 && body.GetProperty("emplacementsLibres").GetInt32() == items.GetRow(Body660).MateriaSlotCount - 2, "equipement : corps, 2 matérias");
        Expect.That(gearReply.Lines[0].Contains("calculé") && gearReply.Lines.Any(line => line.Contains("amélioration :")), "equipement : texte (source, amélioration)");

        // Two-handed weapon counts for both hands.
        var twoHanded = new EquipementSnapshot([new WornPiece(0, TwoHandedWeapon660, false, [], null, null), new WornPiece(2, Head660, false, [], null, null)], null);
        var twoData = Json(Expect.Run(catalog, new TestCharacter { ModuleData = twoHanded }, "equipement"));
        var twoExpected = (int)(items.GetRow(TwoHandedWeapon660).LevelItem.RowId * 2 + items.GetRow(Head660).LevelItem.RowId) / 12;
        Expect.That(twoData.GetProperty("niveauObjetMoyen").GetInt32() == twoExpected && twoData.GetProperty("niveauObjetJeu").ValueKind == JsonValueKind.Null
            && twoData.GetProperty("emplacementsVides").EnumerateArray().All(label => label.GetString() != "Main secondaire"), $"equipement : arme à deux mains comptée deux fois ({twoExpected}), niveau du jeu non lu = null");

        // ── guarantees: indexes are built once ───────────────────────────────
        Expect.That(ReferenceEquals(ShopPlaces.For(catalog), ShopPlaces.For(catalog)) && ReferenceEquals(EconomyGuide.Exchanges(catalog), EconomyGuide.Exchanges(catalog)), "index construits une seule fois");
        Console.WriteLine("Objets, équipement et monnaie : vérifications OK.");
    }
}
