// `nettoyage`: simulation only. Absolute protections win over every rule; rules switch off one by one; never sells.

using System.Text.Json;
using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class NettoyageModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var items = catalog.Sheet<Item>();
        var dyeCategory = catalog.Sheet<ItemUICategory>().First(row => row.Name.ExtractText() == "Teinture").RowId;
        var dye = items.First(row => row.ItemUICategory.RowId == dyeCategory && TradeGuide.IsTradable(row));
        var whistle = items.First(row => row.ItemAction.RowId > 0 && row.ItemAction.ValueNullable?.Action.RowId == 1322 && TradeGuide.IsTradable(row));
        bool Plain(Item row) => !row.Name.IsEmpty && TradeGuide.IsTradable(row) && row.PriceLow > 10 && !row.IsUnique && row.Rarity < 4
                                && !row.IsIndisposable && row.ItemAction.RowId == 0 && row.ItemUICategory.RowId != dyeCategory;
        var cheap = items.First(row => Plain(row) && row.EquipSlotCategory.RowId == 0);
        var valuable = items.First(row => Plain(row) && row.EquipSlotCategory.RowId == 0 && row.RowId != cheap.RowId);
        var unknown = items.First(row => Plain(row) && row.EquipSlotCategory.RowId == 0 && row.RowId != cheap.RowId && row.RowId != valuable.RowId);
        var gear = items.Where(row => Plain(row) && row.EquipSlotCategory.RowId > 0 && row.LevelEquip >= 90).Take(3).ToArray();
        var oldGear = items.First(row => Plain(row) && row.EquipSlotCategory.RowId > 0 && row.LevelEquip is > 1 and < 30);

        MarketPrice Price(Item row, double gil) => new(row.RowId, false, gil, gil, gil, 5, gil, gil, 5, DateTimeOffset.UtcNow);
        var market = new FixedMarket(new()
        {
            [(cheap.RowId, false)] = Price(cheap, 1),
            [(valuable.RowId, false)] = Price(valuable, valuable.PriceLow + 50_000),
            [(dye.RowId, false)] = Price(dye, 1),
            [(whistle.RowId, false)] = Price(whistle, 1),
            [(gear[0].RowId, false)] = Price(gear[0], gear[0].PriceLow + 10),
            [(gear[1].RowId, false)] = Price(gear[1], 1),
            [(gear[2].RowId, false)] = Price(gear[2], 1),
            [(oldGear.RowId, false)] = Price(oldGear, 1),
        }, (0.05, "Kugane"));
        var character = new TestCharacter
        {
            Key = "nett000000000001",
            Levels = new Dictionary<uint, int> { [24] = 100 },
            EquippedItems = [gear[1].RowId],
            ModuleData = new NettoyageSnapshot(new HashSet<uint> { gear[2].RowId }),
            Holdings =
            [
                new InventoryStack(cheap.RowId, 20, false, "sacs"), new InventoryStack(cheap.RowId, 5, false, "sacoche"),
                new InventoryStack(valuable.RowId, 1, false, "sacs"), new InventoryStack(unknown.RowId, 3, false, "sacs"),
                new InventoryStack(dye.RowId, 2, false, "sacs"), new InventoryStack(whistle.RowId, 1, false, "sacs"),
                new InventoryStack(gear[0].RowId, 1, false, "arsenal"), new InventoryStack(gear[0].RowId, 1, false, "servant"),
                new InventoryStack(gear[1].RowId, 1, false, "arsenal"), new InventoryStack(gear[2].RowId, 1, false, "arsenal"),
                new InventoryStack(oldGear.RowId, 1, false, "arsenal"),
            ],
        };

        Expect.That(Expect.Run(catalog, character, "nettoyage", "regle meilleur-ilvl non").Ok, "ancienne règle d’équipement (doublons, anciens)");
        var reply = Expect.Run(catalog, character, "nettoyage", market: market);
        var data = JsonSerializer.SerializeToElement(reply.Data);
        uint[] Ids(string group) => data.GetProperty(group).EnumerateArray().Select(entry => entry.GetProperty("id").GetUInt32()).ToArray();
        string Reason(string group, uint id) => data.GetProperty(group).EnumerateArray().Single(entry => entry.GetProperty("id").GetUInt32() == id).GetProperty("motif").GetString()!;

        Expect.That(reply.Ok && data.GetProperty("simulation").GetBoolean() && reply.Lines[0].Contains("SIMULATION"), "simulation annoncée : " + reply.Lines[0]);
        Expect.That(Ids("vendre").SequenceEqual([cheap.RowId]), "seul l’objet de faible valeur est proposé au PNJ : " + string.Join(",", Ids("vendre")));
        Expect.That(Reason("vendre", cheap.RowId).Contains("faible valeur") && data.GetProperty("vendre")[0].GetProperty("places").GetInt32() == 2,
            "motif + 2 places libérées (sacs et sacoche)");
        Expect.That(data.GetProperty("totaux").GetProperty("gilsPnj").GetDouble() == cheap.PriceLow * 25, "total des gils PNJ");
        Expect.That(Ids("marche").Contains(valuable.RowId), "un objet qui vaut bien plus au marché est gardé pour le tableau des ventes");
        Expect.That(Reason("proteges", dye.RowId).Contains("teinture"), "teinture jamais proposée");
        Expect.That(Reason("proteges", whistle.RowId).Contains("collection"), "monture : état d’apprentissage non lu → protégée");
        Expect.That(Reason("proteges", gear[1].RowId).Contains("porté"), "équipement porté protégé");
        Expect.That(Reason("proteges", gear[2].RowId).Contains("set d’équipement"), "équipement d’un set protégé");
        Expect.That(Reason("proteges", unknown.RowId).Contains("valeur au marché inconnue"), "valeur inconnue protégée");
        string GroupOf(uint id) => new[] { "vendre", "verifier", "sceaux", "marche", "proteges" }.First(group => Ids(group).Contains(id));
        var dupGroup = GroupOf(gear[0].RowId);
        Expect.That(dupGroup is "verifier" or "sceaux" && Reason(dupGroup, gear[0].RowId).Contains("doublon")
            && data.GetProperty(dupGroup).EnumerateArray().Single(entry => entry.GetProperty("id").GetUInt32() == gear[0].RowId).GetProperty("quantite").GetInt32() == 1,
            $"doublon d’équipement : un exemplaire gardé, l’autre à vérifier ou en sceaux (jamais vendu directement) : {dupGroup}");
        var oldGroup = GroupOf(oldGear.RowId);
        Expect.That(oldGroup is "verifier" or "sceaux" && Reason(oldGroup, oldGear.RowId).Contains("glamour"), "équipement ancien : à vérifier (glamour)");
        Expect.That(HighlightPlan.Current is { } plan && plan.GetValueOrDefault((cheap.RowId, false)) == Highlight.Sell
            && plan.GetValueOrDefault((dye.RowId, false)) == Highlight.None, "surbrillance : rouge pour la vente, rien sur une teinture");
        if (data.GetProperty("sceaux").GetArrayLength() > 0)
            Expect.That(data.GetProperty("sceaux")[0].GetProperty("sceaux").GetInt32() > 0 && data.GetProperty("sceaux")[0].GetProperty("motif").GetString()!.Contains("livraison experte"),
                "équipement vert/bleu : livraison experte avec le nombre de sceaux");

        // Rules and lists.
        Expect.That(Expect.Run(catalog, character, "nettoyage", "regle faible-valeur non").Ok, "désactiver une règle");
        var noLow = JsonSerializer.SerializeToElement(Expect.Run(catalog, character, "nettoyage", market: market).Data);
        Expect.That(noLow.GetProperty("vendre").GetArrayLength() == 0 && !noLow.GetProperty("regles").GetProperty("faible-valeur").GetBoolean(), "règle désactivée : plus de proposition");
        Expect.That(Expect.Run(catalog, character, "nettoyage", $"vendre {dye.RowId}").Ok, "liste « vendre »");
        var listed = JsonSerializer.SerializeToElement(Expect.Run(catalog, character, "nettoyage", market: market).Data);
        Expect.That(listed.GetProperty("proteges").EnumerateArray().Any(entry => entry.GetProperty("id").GetUInt32() == dye.RowId),
            "la liste « vendre » ne lève pas une protection absolue (teinture)");
        Expect.That(Expect.Run(catalog, character, "nettoyage", $"garder {cheap.RowId}").Ok && Expect.Run(catalog, character, "nettoyage", "regle faible-valeur oui").Ok, "liste « garder »");
        var kept = JsonSerializer.SerializeToElement(Expect.Run(catalog, character, "nettoyage", market: market).Data);
        Expect.That(kept.GetProperty("vendre").GetArrayLength() == 0 && kept.GetProperty("proteges").EnumerateArray().Any(entry => entry.GetProperty("motif").GetString()!.Contains("garder")),
            "un objet de la liste « garder » n’est jamais proposé");
        Expect.That(!Expect.Run(catalog, character, "nettoyage", "auto").Ok, "mode automatique refusé : le plugin ne vend jamais");

        // Gear already in the glamour dresser: this copy can leave (never if it is worn or in a gear set).
        var dressed = new TestCharacter { Key = "nett000000000003", Levels = new Dictionary<uint, int> { [24] = 100 },
            ModuleData = new NettoyageSnapshot(new HashSet<uint>(), new MirageSnapshot([oldGear.RowId], null)),
            Holdings = [new InventoryStack(oldGear.RowId, 1, false, "arsenal")] };
        Expect.That(Expect.Run(catalog, dressed, "nettoyage", "regle sceaux non").Ok && Expect.Run(catalog, dressed, "nettoyage", "regle meilleur-ilvl non").Ok,
            "règles sceaux et meilleur-ilvl coupées (la coiffeuse seule décide)");
        var dressedData = JsonSerializer.SerializeToElement(Expect.Run(catalog, dressed, "nettoyage", market: market).Data);
        Expect.That(dressedData.GetProperty("vendre").GetArrayLength() == 1 && dressedData.GetProperty("vendre")[0].GetProperty("motif").GetString()!.Contains("coiffeuse"),
            "copie déjà dans la coiffeuse mirage : proposée à la vente");
        // A doubtful listing (no recent sale) is never "kept for the market" blindly.
        var doubtful = new FixedMarket(new() { [(valuable.RowId, false)] = new MarketPrice(valuable.RowId, false, 500_000, null, null, 0, null, null, 0, DateTimeOffset.UtcNow) });
        var lone = new TestCharacter { Key = "nett000000000004", ModuleData = new NettoyageSnapshot(new HashSet<uint>()), Holdings = [new InventoryStack(valuable.RowId, 1, false, "sacs")] };
        var loneData = JsonSerializer.SerializeToElement(Expect.Run(catalog, lone, "nettoyage", market: doubtful).Data);
        Expect.That(loneData.GetProperty("marche").GetArrayLength() == 0, "prix douteux : jamais compté comme valeur sûre");
        // Profile « farm de montures » and highlight switch.
        Expect.That(Expect.Run(catalog, character, "nettoyage", "profil montures").Ok && Expect.Run(catalog, character, "nettoyage", "surbrillance non").Ok, "profil et surbrillance");
        Expect.That(Expect.Run(catalog, character, "nettoyage", market: market).Ok && HighlightPlan.Current is null, "surbrillance coupée : plus rien n’est coloré");

        // Best item level per class and slot (default rule): the better piece is kept, the weaker one leaves,
        // a spare copy of the best leaves too; unique gear is no longer hidden among the protected items.
        var pair = items.Where(row => !row.Name.IsEmpty && row.EquipSlotCategory.RowId == 3 && row.ClassJobCategory.RowId > 0 && row.LevelItem.RowId > 0
                                      && row.PriceLow > 0 && !row.IsIndisposable && row.Rarity < 4)
            .GroupBy(row => row.ClassJobCategory.RowId).First(group => group.Select(row => row.LevelItem.RowId).Distinct().Count() >= 2)
            .OrderBy(row => row.LevelItem.RowId).ToArray();
        var (weak, strong) = (pair[0], pair[^1]);
        var gearOwner = new TestCharacter { Key = "nett000000000005", ModuleData = new NettoyageSnapshot(new HashSet<uint>()),
            Holdings = [new InventoryStack(weak.RowId, 1, false, "arsenal"), new InventoryStack(strong.RowId, 1, false, "arsenal"), new InventoryStack(strong.RowId, 1, false, "arsenal")] };
        // Prix du marché connus et bas (sans prix, une pièce échangeable est protégée : on ne vend pas à l'aveugle).
        var cheapGear = new FixedMarket(new()
        {
            [(weak.RowId, false)] = new MarketPrice(weak.RowId, false, 1, 1, 1, 1, null, null, 5, DateTimeOffset.UtcNow),
            [(strong.RowId, false)] = new MarketPrice(strong.RowId, false, 1, 1, 1, 1, null, null, 5, DateTimeOffset.UtcNow),
        });
        var best = JsonSerializer.SerializeToElement(Expect.Run(catalog, gearOwner, "nettoyage", market: cheapGear).Data);
        var blindGear = JsonSerializer.SerializeToElement(Expect.Run(catalog, gearOwner, "nettoyage", market: new FixedMarket([])).Data);
        Expect.That(!blindGear.GetProperty("vendre").EnumerateArray().Any(entry => entry.GetProperty("id").GetUInt32() == weak.RowId)
            || !TradeGuide.IsTradable(weak), "sans prix du marché, une pièce échangeable n'est jamais proposée à la vente");
        uint[] In(string group) => best.GetProperty(group).EnumerateArray().Select(entry => entry.GetProperty("id").GetUInt32()).ToArray();
        Expect.That(In("vendre").Concat(In("sceaux")).Contains(weak.RowId), $"pièce plus faible ({weak.Name.ExtractText()}, iLvl {weak.LevelItem.RowId}) : proposée");
        Expect.That(best.GetProperty("proteges").EnumerateArray().Any(entry => entry.GetProperty("id").GetUInt32() == strong.RowId
            && entry.GetProperty("motif").GetString()!.StartsWith("gardée pour")) || In("vendre").Concat(In("sceaux")).Contains(strong.RowId),
            "meilleure pièce gardée (ou seule sa copie en trop part)");
        Expect.That(best.GetProperty("vendre").EnumerateArray().Concat(best.GetProperty("sceaux").EnumerateArray())
            .Any(entry => entry.GetProperty("id").GetUInt32() == strong.RowId && entry.GetProperty("motif").GetString()!.Contains("doublon de ta meilleure pièce")
                          && entry.GetProperty("quantite").GetInt32() == 1), "copie en trop de la meilleure pièce : proposée, un exemplaire gardé");

        // Levelling: the best piece the class can wear now is kept, and a piece bought ahead is kept too.
        var gearRows = items.Where(row => !row.Name.IsEmpty && row.EquipSlotCategory.RowId is >= 3 and <= 8 && row.PriceLow > 0 && !row.IsIndisposable
                                          && row.ClassJobCategory.RowId > 0 && row.LevelItem.RowId > 0).ToArray();
        var whm = gearRows.GroupBy(row => (row.EquipSlotCategory.RowId, row.ClassJobCategory.RowId)).First(group => group.Any(row => row.LevelEquip is > 40 and <= 50)
            && group.Any(row => row.LevelEquip is > 1 and <= 30) && group.Any(row => row.LevelEquip is > 50 and <= 60)
            && group.Any(row => row.LevelEquip >= 80)).ToArray();
        var tooFar = whm.Where(row => row.LevelEquip >= 80).MinBy(row => row.LevelItem.RowId);
        var categoryRow = catalog.Sheet<ClassJobCategory>().GetRow(whm[0].ClassJobCategory.RowId);
        var job = catalog.Sheet<ClassJob>().First(row => row.RowId > 0 && QuestAvailability.CategoryColumns.TryGetValue(catalog.ClassJobAbbreviation(row.RowId) ?? "", out var column)
                                                         && column.GetValue(categoryRow) is true);
        var now = whm.Where(row => row.LevelEquip is > 40 and <= 50).MaxBy(row => row.LevelItem.RowId);
        var older = whm.Where(row => row.LevelEquip is > 1 and <= 30).MaxBy(row => row.LevelItem.RowId);
        var later = whm.Where(row => row.LevelEquip is > 50 and <= 60).MaxBy(row => row.LevelItem.RowId);
        var leveller = new TestCharacter { Key = "nett000000000006", Levels = new Dictionary<uint, int> { [job.RowId] = 50 },
            ModuleData = new NettoyageSnapshot(new HashSet<uint>()),
            Holdings = [new InventoryStack(now.RowId, 1, false, "arsenal"), new InventoryStack(older.RowId, 1, false, "arsenal"), new InventoryStack(later.RowId, 1, false, "arsenal")] };
        // A piece far above the class level (30+ levels) is not "bought ahead": checked only when no other class keeps it.
        // Prix du marché connus et bas pour ces pièces : sans prix, l'équipement échangeable est protégé (on ne vend pas à l'aveugle).
        var levelPrices = new FixedMarket(new[] { now, older, later }.ToDictionary(row => (row.RowId, false),
            row => new MarketPrice(row.RowId, false, 1, 1, 1, 1, null, null, 5, DateTimeOffset.UtcNow)));
        var lev = JsonSerializer.SerializeToElement(Expect.Run(catalog, leveller, "nettoyage", market: levelPrices).Data);
        string Where(uint id) => new[] { "vendre", "sceaux", "verifier", "marche", "proteges" }.First(group => lev.GetProperty(group).EnumerateArray().Any(entry => entry.GetProperty("id").GetUInt32() == id));
        Expect.That(Where(now.RowId) == "proteges" && Where(later.RowId) == "proteges" && Where(older.RowId) is "vendre" or "sceaux",
            $"montée de niveau : pièce équipable gardée ({Where(now.RowId)}), pièce achetée en avance gardée ({Where(later.RowId)}), ancienne pièce proposée ({Where(older.RowId)})");

        // Gear sets not read: every piece of gear stays protected.
        var blind = new TestCharacter { Key = "nett000000000002", Levels = new Dictionary<uint, int> { [24] = 100 }, ModuleData = new NettoyageSnapshot(null),
            Holdings = [new InventoryStack(oldGear.RowId, 1, false, "arsenal")] };
        var blindData = JsonSerializer.SerializeToElement(Expect.Run(catalog, blind, "nettoyage", market: market).Data);
        Expect.That(blindData.GetProperty("proteges").GetArrayLength() == 1 && blindData.GetProperty("verifier").GetArrayLength() == 0, "sets non lus : équipement protégé");

        // Point 4: an NPC sale is never decided on one cheap listing. No recent sale (not reliable) or a cheap listing next to
        // a much higher recent sale: the item goes to "check", never to the NPC list.
        var shaky = new FixedMarket(new()
        {
            [(cheap.RowId, false)] = new MarketPrice(cheap.RowId, false, 1, null, null, 0.2, null, null, 0, DateTimeOffset.UtcNow),
            [(valuable.RowId, false)] = new MarketPrice(valuable.RowId, false, 1, 1, valuable.PriceLow + 5_000, 5, null, null, 0, DateTimeOffset.UtcNow),
        });
        var shakyOwner = new TestCharacter { Key = "nett000000000007", ModuleData = new NettoyageSnapshot(new HashSet<uint>()),
            Holdings = [new InventoryStack(cheap.RowId, 3, false, "sacs"), new InventoryStack(valuable.RowId, 3, false, "sacs")] };
        var shakyData = JsonSerializer.SerializeToElement(Expect.Run(catalog, shakyOwner, "nettoyage", market: shaky).Data);
        bool Has(JsonElement element, string group, uint id) => element.GetProperty(group).EnumerateArray().Any(entry => entry.GetProperty("id").GetUInt32() == id);
        Expect.That(!Has(shakyData, "vendre", cheap.RowId) && Has(shakyData, "verifier", cheap.RowId), "annonce isolée sans vente : à vérifier, jamais au PNJ");
        Expect.That(!Has(shakyData, "vendre", valuable.RowId) && !shakyData.GetProperty("vendre").EnumerateArray().Any(), "annonce bradée mais vente récente élevée : jamais au PNJ");
        Expect.That(new MarketPrice(1, false, 1, 1, 9_000, 5, null, null, 0, null).DecisionPrice == 9_000 && new MarketPrice(1, false, 500, 400, null, 5, null, null, 0, null).DecisionPrice == 500,
            "prix de décision : max(annonce, vente récente)");

        // Point 5: seals are bounded by the room under the rank cap, and need a Grand Company.
        var sealsByLevel = NettoyageModule.SealsByLevel(catalog.Sheet<GCSupplyDutyReward>());
        var expert = items.First(row => Plain(row) && row.EquipSlotCategory.RowId > 0 && row.LevelEquip is > 10 and < 60 && NettoyageModule.ExpertSeals(row, sealsByLevel) is not null);
        var perPiece = NettoyageModule.ExpertSeals(expert, sealsByLevel)!.Value;
        var expertMarket = new FixedMarket(new() { [(expert.RowId, false)] = Price(expert, 1) });
        JsonElement SealRun(string key, uint company, int held, int cap)
        {
            var owner = new TestCharacter { Key = key, Levels = new Dictionary<uint, int> { [24] = 100 }, Company = company, CompanyRank = 7,
                Snapshot = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [20] = held }, GrandCompanySealCap = cap },
                ModuleData = new NettoyageSnapshot(new HashSet<uint>()), Holdings = [new InventoryStack(expert.RowId, 1, false, "arsenal")] };
            Expect.Run(catalog, owner, "nettoyage", "regle meilleur-ilvl non");
            return JsonSerializer.SerializeToElement(Expect.Run(catalog, owner, "nettoyage", market: expertMarket).Data);
        }
        Expect.That(Has(SealRun("nett000000000008", 1, 1_000, 45_000), "sceaux", expert.RowId), "sceaux : de la place sous le plafond, livraison experte proposée");
        Expect.That(!Has(SealRun("nett000000000009", 1, 45_000, 45_000), "sceaux", expert.RowId), "sceaux : plafond atteint, plus de livraison experte");
        Expect.That(!Has(SealRun("nett00000000000a", 1, 45_000 - perPiece + 1, 45_000), "sceaux", expert.RowId), "sceaux : la pièce dépasserait le plafond, refusée");
        var overCap = SealRun("nett00000000000b", 1, 45_000, 45_000);
        Expect.That(Has(overCap, "vendre", expert.RowId) || Has(overCap, "verifier", expert.RowId), "au-delà du plafond : PNJ ou à vérifier");
        var noCompanyRun = SealRun("nett00000000000c", 0, 0, 0);
        Expect.That(noCompanyRun.GetProperty("sceaux").GetArrayLength() == 0, "sans compagnie : aucun groupe sceaux");
        Console.WriteLine("Nettoyage (simulation) : vérifications OK.");
    }
}
