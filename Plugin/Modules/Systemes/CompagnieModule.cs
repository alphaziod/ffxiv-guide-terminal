// `compagnie`: Grand Company rank, next promotion, seals, supply rewards, squadron and best seal purchases.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class CompagnieModule : IGuideModule
{
    private const int PurchaseCandidates = 30;
    private const double MinimumVelocity = 0.3;
    /// <summary>ClassJobCategory rows of the crafters and gatherers, who deliver supply and provisioning items.</summary>
    private static readonly uint[] SupplyCategories = [32, 33];

    public IReadOnlyCollection<string> Modes => ["compagnie"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests | ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var character = context.Character;
        if (character.GrandCompanyId is not { } company)
            return GuideReply.Error("Grande Compagnie non lue pour l’instant : attends que le personnage soit chargé.");
        if (company is < 1 or > 3)
            return GuideReply.Error("Ce personnage n’a rejoint aucune Grande Compagnie (le Maelstrom, l’ordre des Deux Vipères et les Immortels recrutent à partir de la quête de niveau 20).");
        var companyName = data.Sheet<GrandCompany>().GetRowOrDefault(company)?.Name.ExtractText() ?? $"Grande Compagnie #{company}";
        var ranks = data.Sheet<GrandCompanyRank>();
        var rank = character.GrandCompanyRank(company);
        var lines = new List<string>();
        if (rank is not { } current)
        {
            lines.Add($"{companyName} — grade non lu.");
            return GuideReply.Output([.. lines]);
        }

        var snapshot = character.Activities;
        var seals = snapshot?.Currencies.GetValueOrDefault(19 + company);
        var tableCap = ranks.GetRowOrDefault((uint)current)?.MaxSeals;
        // The cap read in game wins over the sheet value.
        var detectedCap = snapshot?.GrandCompanySealCap is > 0 ? snapshot.GrandCompanySealCap : null;
        var cap = detectedCap ?? (tableCap is > 0 ? (int?)tableCap : null);
        lines.Add($"{companyName} — grade {current} ({RankName(data, company, (uint)current)}) · détecté.");
        var sealName = SystemeText.ItemName(data, 19 + company);
        lines.Add(seals is { } held
            ? $"Sceaux : {Gil.Number(held)}{(cap is { } limit ? $" / {Gil.Number(limit)} ({(detectedCap is null ? "plafond du grade, calculé" : "plafond détecté")})" : "")} · {sealName} · détecté."
            : $"Sceaux ({sealName}) : non lus.");

        var promotion = Promotion(context, company, current, seals, lines);

        lines.AddRange(Supply(context));
        var squadron = Squadron(context, lines);
        var purchases = Purchases(context, company, current, lines);

        return new GuideReply(true, lines)
        {
            Data = new
            {
                compagnie = companyName, grade = current, nomDuGrade = RankName(data, company, (uint)current), sceaux = seals, plafond = cap,
                promotion, escadron = squadron, achats = purchases,
            },
        };
    }

    /// <summary>French rank title. The sheet keeps one text per gender: both are shown when they differ.</summary>
    internal static string RankName(GameCatalog data, uint company, uint rank)
    {
        string? Male(uint row) => company switch
        {
            1 => data.Sheet<GCRankLimsaMaleText>().GetRowOrDefault(row)?.Singular.ExtractText(),
            2 => data.Sheet<GCRankGridaniaMaleText>().GetRowOrDefault(row)?.Singular.ExtractText(),
            _ => data.Sheet<GCRankUldahMaleText>().GetRowOrDefault(row)?.Singular.ExtractText(),
        };
        string? Female(uint row) => company switch
        {
            1 => data.Sheet<GCRankLimsaFemaleText>().GetRowOrDefault(row)?.Singular.ExtractText(),
            2 => data.Sheet<GCRankGridaniaFemaleText>().GetRowOrDefault(row)?.Singular.ExtractText(),
            _ => data.Sheet<GCRankUldahFemaleText>().GetRowOrDefault(row)?.Singular.ExtractText(),
        };
        var male = Male(rank);
        var female = Female(rank);
        if (string.IsNullOrWhiteSpace(male))
            return $"grade {rank}";
        return string.IsNullOrWhiteSpace(female) || male == female ? male : $"{male} / {female}";
    }

    private static object? Promotion(ModuleContext context, uint company, int current, int? seals, List<string> lines)
    {
        var data = context.Data;
        var ranks = data.Sheet<GrandCompanyRank>();
        var target = ranks.GetRowOrDefault((uint)current + 1);
        if (target is not { } next || next.MaxSeals == 0)
        {
            lines.Add("Promotion : grade maximum atteint (aucun grade suivant dans les données).");
            return null;
        }
        var quest = (company switch { 1 => next.QuestMaelstrom, 2 => next.QuestSerpents, _ => next.QuestFlames }).RowId;
        lines.Add($"Prochaine promotion : {RankName(data, company, next.RowId)} (grade {next.RowId}) · calculé depuis la feuille GrandCompanyRank (ligne du grade visé).");
        var conditions = new List<object>();
        if (next.RequiredSeals > 0)
        {
            var enough = seals is { } held ? held >= next.RequiredSeals : (bool?)null;
            lines.Add($"  - Sceaux : {Gil.Number(next.RequiredSeals)} requis · {(seals is { } have ? $"{Gil.Number(have)} possédés · {(enough == true ? "suffisant" : $"il manque {Gil.Number(next.RequiredSeals - have)}")}" : "possédés non lus")}.");
            conditions.Add(new { type = "sceaux", requis = next.RequiredSeals, possedes = seals, rempli = enough });
        }
        else
            lines.Add("  - Sceaux : aucun coût dans les données pour ce grade.");
        if (quest != 0)
        {
            var done = context.Character.Completed(quest);
            lines.Add($"  - Quête : {new Locator(data).Quest(quest)} · {(done ? "terminée" : "à faire")} · détecté.");
            conditions.Add(new { type = "quete", id = quest, rempli = done });
        }
        if (next.RequiredHuntingLogRank > 0)
        {
            lines.Add($"  - Journal de chasse : rang {next.RequiredHuntingLogRank} requis · état non lu (ouvre le journal de chasse pour vérifier).");
            conditions.Add(new { type = "journalDeChasse", requis = (int)next.RequiredHuntingLogRank, rempli = (bool?)null });
        }
        return new { grade = next.RowId, nom = RankName(data, company, next.RowId), conditions };
    }

    /// <summary>Seals earned per supply delivery at the character's best crafter or gatherer level (static sheet values).</summary>
    private static IEnumerable<string> Supply(ModuleContext context)
    {
        var data = context.Data;
        var jobs = data.Sheet<ClassJob>().Where(job => SupplyCategories.Contains(job.ClassJobCategory.RowId)).Select(job => job.RowId).ToHashSet();
        var best = context.Character.JobLevels.Where(entry => jobs.Contains(entry.Key)).Select(entry => entry.Value).DefaultIfEmpty(0).Max();
        if (best <= 0 || data.Sheet<GCSupplyDutyReward>().GetRowOrDefault((uint)best) is not { } reward)
        {
            yield return "Approvisionnement : niveau d’artisan ou de récolteur non lu, récompenses non calculables.";
            yield break;
        }
        yield return $"Approvisionnement (niveau {best}, calculé) : {Gil.Number(reward.SealsSupply)} sceaux par livraison, {Gil.Number(reward.SealsProvisioning)} par ravitaillement, {Gil.Number(reward.SealsExpertDelivery)} en livraison experte.";
        var reset = ResetClock.Period(ResetKind.GrandCompany, context.Now)!.Value.End;
        yield return $"  La liste du jour (objets demandés) n’est pas lisible hors de l’interface de l’officier ; elle change {context.Local(reset)}.";
    }

    private static object? Squadron(ModuleContext context, List<string> lines)
    {
        var members = context.Character.Activities?.SquadronMembers;
        var snapshot = context.SnapshotAs<CompagnieSnapshot>();
        if (members is 0)
        {
            lines.Add("Escadron : pas encore formé · détecté.");
            return new { formé = false };
        }
        if (snapshot is null)
        {
            lines.Add($"Escadron : {(members is { } count ? $"{count} membres · détecté ; " : "")}missions et entraînements non lus.");
            return null;
        }
        var data = context.Data;
        string Timer(DateTimeOffset? end, int id, string kind, string label)
        {
            if (id == 0 && end is null)
                return $"{label} : aucun{(kind == "mission" ? "e" : "")} en cours · détecté.";
            var name = kind == "mission" ? data.Sheet<GcArmyExpedition>().GetRowOrDefault((uint)id)?.Name.ExtractText() : data.Sheet<GcArmyTraining>().GetRowOrDefault((uint)id)?.Name.ExtractText();
            var what = string.IsNullOrWhiteSpace(name) ? "" : $" « {name} »";
            return end is { } finish && finish > context.Now ? $"{label}{what} : en cours, fin {context.Local(finish)} · détecté."
                : $"{label}{what} : terminé{(kind == "mission" ? "e" : "")}, à récupérer auprès du sergent recruteur · détecté.";
        }
        lines.Add($"Escadron{(members is { } n ? $" ({n} membres)" : "")} :");
        lines.Add("  " + Timer(snapshot.MissionDone, snapshot.ExpeditionId, "mission", "Mission"));
        lines.Add("  " + Timer(snapshot.TrainingDone, snapshot.TrainingId, "entraînement", "Entraînement"));
        return new { membres = members, mission = snapshot.ExpeditionId, finMission = snapshot.MissionDone, entrainement = snapshot.TrainingId, finEntrainement = snapshot.TrainingDone };
    }

    /// <summary>Best seal purchases, from the shared exchange index, priced on the market when it is available.</summary>
    private static object? Purchases(ModuleContext context, uint company, int rank, List<string> lines)
    {
        var data = context.Data;
        var items = data.Sheet<Item>();
        var offers = EconomyGuide.Exchanges(data).ByCurrency[19 + company]
            .Where(offer => items.GetRowOrDefault(offer.ItemId) is { } item && TradeGuide.IsTradable(item) && RequiredRank(offer) <= rank)
            .Take(400).ToArray();
        if (offers.Length == 0)
        {
            lines.Add("Achats de sceaux : aucune conversion revendable à ton grade dans les données.");
            return null;
        }
        if (context.Market is null || context.Character.HomeWorldId == 0)
        {
            lines.Add($"Achats de sceaux : {offers.Length} objets revendables à ton grade ; prix du marché indisponibles (monde d’origine inconnu ou service hors ligne).");
            return null;
        }
        IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices;
        try
        {
            prices = context.Market.Prices(offers.Select(offer => offer.ItemId).Distinct().ToArray(), context.Character.HomeWorldId);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            lines.Add("Achats de sceaux : Universalis ne répond pas, réessaie dans quelques minutes.");
            return null;
        }
        var tax = context.Market.TaxRate(context.Character.HomeWorldId).Rate;
        var ranked = offers
            .Select(offer => prices.TryGetValue((offer.ItemId, false), out var price) && price.SellPrice is { } sell && price.Reliable && price.WorldVelocity >= MinimumVelocity
                ? (Offer: offer, PerSeal: sell * (1 - tax) * offer.Quantity / offer.Cost, Velocity: price.WorldVelocity, Updated: price.Updated)
                : ((Exchange Offer, double PerSeal, double Velocity, DateTimeOffset? Updated)?)null)
            .OfType<(Exchange Offer, double PerSeal, double Velocity, DateTimeOffset? Updated)>()
            .OrderByDescending(entry => entry.PerSeal).Take(5).ToArray();
        if (ranked.Length == 0)
        {
            lines.Add("Achats de sceaux : aucune revente régulière (au moins 0,3 vente par jour) parmi les objets de ton grade.");
            return null;
        }
        lines.Add($"Meilleurs achats de sceaux (revente nette de taxe {Gil.Rate(tax * 100)} %, prix Universalis, estimé) :");
        foreach (var (offer, perSeal, velocity, updated) in ranked)
            lines.Add($"  {SystemeText.ItemName(data, offer.ItemId)}{(offer.Quantity > 1 ? $" ×{offer.Quantity}" : "")} — {Gil.Number(offer.Cost)} sceaux · ≈ {Gil.Format(perSeal)} par sceau · {Gil.Rate(velocity)} ventes/jour" +
                (updated is { } at ? $" · relevé {SystemeText.Age(at, context.Now)}" : ""));
        return ranked.Select(entry => new { objet = entry.Offer.ItemId, nom = SystemeText.ItemName(data, entry.Offer.ItemId), cout = entry.Offer.Cost,
            quantite = entry.Offer.Quantity, gilsParSceau = Math.Round(entry.PerSeal, 1), ventesParJour = entry.Velocity, nature = "estimé" }).ToArray();
    }

    /// <summary>Rank written in the vendor label by the exchange index ("… (grade 7 requis)").</summary>
    private static int RequiredRank(Exchange offer) =>
        int.TryParse(new string(offer.Vendor.SkipWhile(character => !char.IsDigit(character)).TakeWhile(char.IsDigit).ToArray()), out var rank) ? rank : 0;
}
