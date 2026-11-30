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
            return GuideReply.Error(Loc.T("Grande Compagnie non lue pour l’instant : attends que le personnage soit chargé."));
        if (company is < 1 or > 3)
            return GuideReply.Error(Loc.T("Ce personnage n’a rejoint aucune Grande Compagnie (le Maelstrom, l’ordre des Deux Vipères et les Immortels recrutent à partir de la quête de niveau 20)."));
        var companyName = data.Sheet<GrandCompany>().GetRowOrDefault(company)?.Name.ExtractText() ?? Loc.F("Grande Compagnie #{0}", company);
        var rank = character.GrandCompanyRank(company);
        var lines = new List<string>();
        if (rank is not { } current)
        {
            lines.Add(Loc.F("{0} — grade non lu.", companyName));
            return GuideReply.Output([.. lines]);
        }

        var (seals, cap, detectedCap) = SealStatus(data, character, company, current);
        lines.Add(Loc.F("{0} — grade {1} ({2}) · détecté.", companyName, current, RankName(data, company, (uint)current)));
        var sealName = SystemeText.ItemName(data, 19 + company);
        lines.Add(seals is { } held
            ? Loc.F("Sceaux : {0}{1} · {2} · détecté.", Gil.Number(held), cap is { } limit ? Loc.F(" / {0} ({1})", Gil.Number(limit), detectedCap is null ? Loc.T("plafond du grade, calculé") : Loc.T("plafond détecté")) : "", sealName)
            : Loc.F("Sceaux ({0}) : non lus.", sealName));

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

    /// <summary>Seals held and the rank's cap. The cap read in game wins over the sheet value (second flag: it was read in game).
    /// Shared with the `farm` mode, which shows how many seals still fit.</summary>
    internal static (int? Held, int? Cap, int? DetectedCap) SealStatus(GameCatalog data, ICharacter character, uint company, int rank)
    {
        var snapshot = character.Activities;
        var held = snapshot?.Currencies.GetValueOrDefault(19 + company);
        var tableCap = data.Sheet<GrandCompanyRank>().GetRowOrDefault((uint)rank)?.MaxSeals;
        var detectedCap = snapshot?.GrandCompanySealCap is > 0 ? snapshot.GrandCompanySealCap : null;
        return (held, detectedCap ?? (tableCap is > 0 ? (int?)tableCap : null), detectedCap);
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
            return Loc.F("grade {0}", rank);
        return string.IsNullOrWhiteSpace(female) || male == female ? male : $"{male} / {female}";
    }

    private static object? Promotion(ModuleContext context, uint company, int current, int? seals, List<string> lines)
    {
        var data = context.Data;
        var ranks = data.Sheet<GrandCompanyRank>();
        var target = ranks.GetRowOrDefault((uint)current + 1);
        if (target is not { } next || next.MaxSeals == 0)
        {
            lines.Add(Loc.T("Promotion : grade maximum atteint (aucun grade suivant dans les données)."));
            return null;
        }
        var quest = (company switch { 1 => next.QuestMaelstrom, 2 => next.QuestSerpents, _ => next.QuestFlames }).RowId;
        lines.Add(Loc.F("Prochaine promotion : {0} (grade {1}) · calculé depuis la feuille GrandCompanyRank (ligne du grade visé).", RankName(data, company, next.RowId), next.RowId));
        var conditions = new List<object>();
        if (next.RequiredSeals > 0)
        {
            var enough = seals is { } held ? held >= next.RequiredSeals : (bool?)null;
            lines.Add(Loc.F("  - Sceaux : {0} requis · {1}.", Gil.Number(next.RequiredSeals), seals is { } have ? Loc.F("{0} possédés · {1}", Gil.Number(have), enough == true ? Loc.T("suffisant") : Loc.F("il manque {0}", Gil.Number(next.RequiredSeals - have))) : Loc.T("possédés non lus")));
            conditions.Add(new { type = "sceaux", requis = next.RequiredSeals, possedes = seals, rempli = enough });
        }
        else
            lines.Add(Loc.T("  - Sceaux : aucun coût dans les données pour ce grade."));
        if (quest != 0)
        {
            var done = context.Character.Completed(quest);
            lines.Add(Loc.F("  - Quête : {0} · {1} · détecté.", new Locator(data).Quest(quest), done ? Loc.T("terminée") : Loc.T("à faire")));
            conditions.Add(new { type = "quete", id = quest, rempli = done });
        }
        if (next.RequiredHuntingLogRank > 0)
        {
            lines.Add(Loc.F("  - Journal de chasse : rang {0} requis · état non lu (ouvre le journal de chasse pour vérifier).", next.RequiredHuntingLogRank));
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
            yield return Loc.T("Approvisionnement : niveau d’artisan ou de récolteur non lu, récompenses non calculables.");
            yield break;
        }
        yield return Loc.F("Approvisionnement (niveau {0}, calculé) : {1} sceaux par livraison, {2} par ravitaillement, {3} en livraison experte.", best, Gil.Number(reward.SealsSupply), Gil.Number(reward.SealsProvisioning), Gil.Number(reward.SealsExpertDelivery));
        var reset = ResetClock.Period(ResetKind.GrandCompany, context.Now)!.Value.End;
        yield return Loc.F("  La liste du jour (objets demandés) n’est pas lisible hors de l’interface de l’officier ; elle change {0}.", context.Local(reset));
    }

    private static object? Squadron(ModuleContext context, List<string> lines)
    {
        var members = context.Character.Activities?.SquadronMembers;
        var snapshot = context.SnapshotAs<CompagnieSnapshot>();
        if (members is 0)
        {
            lines.Add(Loc.T("Escadron : pas encore formé · détecté."));
            return new { formé = false };
        }
        if (snapshot is null)
        {
            lines.Add(Loc.F("Escadron : {0}missions et entraînements non lus.", members is { } count ? Loc.F("{0} membres · détecté ; ", count) : ""));
            return null;
        }
        var data = context.Data;
        string Timer(DateTimeOffset? end, int id, string kind, string label)
        {
            if (id == 0 && end is null)
                return kind == "mission" ? Loc.F("{0} : aucune en cours · détecté.", label) : Loc.F("{0} : aucun en cours · détecté.", label);
            var name = kind == "mission" ? data.Sheet<GcArmyExpedition>().GetRowOrDefault((uint)id)?.Name.ExtractText() : data.Sheet<GcArmyTraining>().GetRowOrDefault((uint)id)?.Name.ExtractText();
            var what = string.IsNullOrWhiteSpace(name) ? "" : $" « {name} »";
            return end is { } finish && finish > context.Now ? Loc.F("{0}{1} : en cours, fin {2} · détecté.", label, what, context.Local(finish))
                : kind == "mission" ? Loc.F("{0}{1} : terminée, à récupérer auprès du sergent recruteur · détecté.", label, what)
                : Loc.F("{0}{1} : terminé, à récupérer auprès du sergent recruteur · détecté.", label, what);
        }
        lines.Add(Loc.F("Escadron{0} :", members is { } n ? Loc.F(" ({0} membres)", n) : ""));
        lines.Add("  " + Timer(snapshot.MissionDone, snapshot.ExpeditionId, "mission", Loc.T("Mission")));
        lines.Add("  " + Timer(snapshot.TrainingDone, snapshot.TrainingId, "entraînement", Loc.T("Entraînement")));
        return new { membres = members, mission = snapshot.ExpeditionId, finMission = snapshot.MissionDone, entrainement = snapshot.TrainingId, finEntrainement = snapshot.TrainingDone };
    }

    /// <summary>Best seal purchases, from the shared exchange index, priced on the market when it is available.</summary>
    private static object? Purchases(ModuleContext context, uint company, int rank, List<string> lines)
    {
        var data = context.Data;
        var items = data.Sheet<Item>();
        var offers = EconomyGuide.Exchanges(data).ByCurrency[19 + company]
            .Where(offer => items.GetRowOrDefault(offer.ItemId) is { } item && TradeGuide.IsTradable(item) && offer.RequiredRank <= rank)
            .Take(400).ToArray();
        if (offers.Length == 0)
        {
            lines.Add(Loc.T("Achats de sceaux : aucune conversion revendable à ton grade dans les données."));
            return null;
        }
        if (context.Market is null || context.Character.HomeWorldId == 0)
        {
            lines.Add(Loc.F("Achats de sceaux : {0} objets revendables à ton grade ; prix du marché indisponibles (monde d’origine inconnu ou service hors ligne).", offers.Length));
            return null;
        }
        IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices;
        try
        {
            prices = context.Market.Prices(offers.Select(offer => offer.ItemId).Distinct().ToArray(), context.Character.HomeWorldId);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            lines.Add(Loc.T("Achats de sceaux : Universalis ne répond pas, réessaie dans quelques minutes."));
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
            lines.Add(Loc.T("Achats de sceaux : aucune revente régulière (au moins 0,3 vente par jour) parmi les objets de ton grade."));
            return null;
        }
        lines.Add(Loc.F("Meilleurs achats de sceaux (revente nette de taxe {0} %, prix Universalis, estimé) :", Gil.Rate(tax * 100)));
        foreach (var (offer, perSeal, velocity, updated) in ranked)
            lines.Add(Loc.F("  {0}{1} — {2} sceaux · ≈ {3} par sceau · {4} ventes/jour", SystemeText.ItemName(data, offer.ItemId), offer.Quantity > 1 ? $" ×{offer.Quantity}" : "", Gil.Number(offer.Cost), Gil.Format(perSeal), Gil.Rate(velocity)) +
                (updated is { } at ? Loc.F(" · relevé {0}", SystemeText.Age(at, context.Now)) : ""));
        return ranked.Select(entry => new { objet = entry.Offer.ItemId, nom = SystemeText.ItemName(data, entry.Offer.ItemId), cout = entry.Offer.Cost,
            quantite = entry.Offer.Quantity, gilsParSceau = Math.Round(entry.PerSeal, 1), ventesParJour = entry.Velocity, nature = "estimé" }).ToArray();
    }
}
