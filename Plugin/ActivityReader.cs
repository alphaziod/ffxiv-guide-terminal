// Reads recurring-activity state from game memory, on the game thread (called from LiveCharacter).
// Each part is read separately: a part the game does not expose leaves its value null instead of
// failing the whole snapshot.

using System.Security.Cryptography;
using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using GameInstanceContent = FFXIVClientStructs.FFXIV.Client.Game.UI.InstanceContent;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using SheetInstanceContent = Lumina.Excel.Sheets.InstanceContent;

namespace GuideFFXIVTerminal;

/// <summary>What the activity commands need besides game memory (prepared from the sheets).</summary>
/// <param name="Roulettes">ContentRoulette rows with a daily bonus.</param>
/// <param name="Duties">Duties followed by `farm` and `endgame`.</param>
/// <param name="LimitedTomestone">Item id of the tomestone with a weekly cap.</param>
/// <param name="Region">WorldRegionGroup of the home world.</param>
/// <param name="CurrencyItems">Every currency item (ItemUICategory 63 and 100), read even when the balance is 0.</param>
/// <param name="ChallengeLog">ContentsNote rows (challenge log entries).</param>
internal sealed record ActivityInputs(uint[] Roulettes, ContentFinderCondition[] Duties, uint LimitedTomestone, uint Region,
    uint[] CurrencyItems, uint[] ChallengeLog, Mount[] Mounts, Companion[] Minions, Orchestrion[] Orchestrion,
    TripleTriadCard[] Cards, AozAction[] BlueSpells, Adventure[] Vistas, Lumina.Excel.Sheets.Achievement[] Achievements);

internal static class ActivityReader
{
    internal static unsafe ActivitySnapshot Read(ulong contentId, IGameInventory inventory, IUnlockState unlocks, uint grandCompany, ActivityInputs inputs)
    {
        var snapshot = new ActivitySnapshot { CharacterKey = Key(contentId), Region = inputs.Region };

        var roulettes = new Dictionary<uint, bool>();
        Try(() =>
        {
            var instance = GameInstanceContent.Instance();
            if (instance is not null)
                foreach (var id in inputs.Roulettes)
                    roulettes[id] = instance->IsRouletteComplete((byte)id);
        });
        snapshot = snapshot with { Roulettes = roulettes };

        Try(() =>
        {
            var quests = QuestManager.Instance();
            if (quests is null)
                return;
            snapshot = snapshot with
            {
                TribeAllowances = (int)quests->GetBeastTribeAllowance(),
                LeveAllowances = quests->NumLeveAllowances,
                NextLeveAllowances = FromUnix(QuestManager.GetNextLeveAllowancesUnixTimestamp()),
            };
        });
        Try(() =>
        {
            var supply = SatisfactionSupplyManager.Instance();
            if (supply is not null)
                snapshot = snapshot with { CustomDeliveryAllowances = (int)supply->GetRemainingAllowances() };
        });
        Try(() =>
        {
            var state = GamePlayerState.Instance();
            if (state is null)
                return;
            var hasJournal = state->HasWeeklyBingoJournal;
            snapshot = snapshot with
            {
                HasWondrousTails = hasJournal,
                WondrousTailsStickers = hasJournal ? state->WeeklyBingoNumPlacedStickers : null,
                WondrousTailsSecondChances = hasJournal ? (int)state->WeeklyBingoNumSecondChancePoints : null,
                WondrousTailsExpires = hasJournal ? FromUnix(state->GetWeeklyBingoExpireUnixTimestamp()) : null,
            };
        });
        Try(() =>
        {
            var ui = UIState.Instance();
            if (ui is null)
                return;
            snapshot = snapshot with
            {
                MapTimerRead = true,
                NextMapAllowance = FromUnix(ui->GetNextMapAllowanceTimestamp()),
                NextChallengeLogReset = FromUnix(ui->GetNextChallengeLogResetTimestamp()),
                FrontlineWeeklyMatches = ui->PvPProfile.IsLoaded ? ui->PvPProfile.FrontlineWeeklyMatches : null,
            };
        });
        Try(() => snapshot = snapshot with { Retainers = ReadRetainers() });
        Try(() =>
        {
            // Every known currency, including those at 0: the economy view lists them all.
            var currencies = new Dictionary<uint, int>();
            var manager = InventoryManager.Instance();
            if (manager is not null)
                foreach (var id in inputs.CurrencyItems)
                    currencies[id] = manager->GetInventoryItemCount(id);
            foreach (var slot in inventory.GetInventoryItems(GameInventoryType.Currency))
                if (slot.BaseItemId > 0 && slot.Quantity > 0)
                    currencies[slot.BaseItemId] = Math.Max(currencies.GetValueOrDefault(slot.BaseItemId), (int)slot.Quantity);
            snapshot = snapshot with { Currencies = currencies };
        });
        Try(() =>
        {
            var state = GamePlayerState.Instance();
            var ui = UIState.Instance();
            snapshot = snapshot with
            {
                IsMentor = state is null ? null : state->IsMentor(),
                AverageItemLevel = ui is null ? null : ui->CurrentItemLevel,
            };
        });
        Try(() =>
        {
            var note = FFXIVClientStructs.FFXIV.Client.Game.UI.ContentsNote.Instance();
            if (note is null)
                return;
            var done = new HashSet<uint>();
            foreach (var id in inputs.ChallengeLog)
                if (note->IsContentNoteComplete((int)id))
                    done.Add(id);
            snapshot = snapshot with { ChallengeLogDone = done };
        });
        Try(() =>
        {
            var army = GcArmyManager.Instance();
            if (army is not null && army->Data is not null)
                snapshot = snapshot with { SquadronMembers = (int)army->GetMemberCount() };
        });
        Try(() =>
        {
            var collections = new Dictionary<string, (int, int)>
            {
                ["Montures"] = (inputs.Mounts.Count(unlocks.IsMountUnlocked), inputs.Mounts.Length),
                ["Mini-familiers"] = (inputs.Minions.Count(unlocks.IsCompanionUnlocked), inputs.Minions.Length),
                ["Partitions d’orchestrion"] = (inputs.Orchestrion.Count(unlocks.IsOrchestrionUnlocked), inputs.Orchestrion.Length),
                ["Cartes de Triple Triade"] = (inputs.Cards.Count(unlocks.IsTripleTriadCardUnlocked), inputs.Cards.Length),
                ["Sorts de mage bleu"] = (inputs.BlueSpells.Count(unlocks.IsAozActionUnlocked), inputs.BlueSpells.Length),
                ["Panoramas (carnet d’exploration)"] = (inputs.Vistas.Count(unlocks.IsAdventureComplete), inputs.Vistas.Length),
            };
            // The achievement list is only loaded once the player opens the achievements window.
            if (unlocks.IsAchievementListLoaded)
                collections["Hauts faits"] = (inputs.Achievements.Count(unlocks.IsAchievementComplete), inputs.Achievements.Length);
            snapshot = snapshot with { Collections = collections };
        });
        Try(() =>
        {
            var items = InventoryManager.Instance();
            if (items is null)
                return;
            snapshot = snapshot with
            {
                WeeklyTomestones = items->GetWeeklyAcquiredTomestoneCount(),
                WeeklyTomestoneLimit = InventoryManager.GetLimitedTomestoneWeeklyLimit(),
                LimitedTomestoneItem = inputs.LimitedTomestone == 0 ? null : inputs.LimitedTomestone,
                GrandCompanySealCap = grandCompany is >= 1 and <= 3 ? (int)items->GetMaxCompanySeals((byte)grandCompany) : null,
            };
        });
        Try(() =>
        {
            var duties = new Dictionary<uint, DutyState>();
            foreach (var duty in inputs.Duties)
                if (duty.Content.GetValueOrDefault<SheetInstanceContent>() is { RowId: > 0 } content)
                    duties[duty.RowId] = new DutyState(duty.RowId, unlocks.IsInstanceContentUnlocked(content),
                        UIState.IsInstanceContentCompleted(content.RowId));
            snapshot = snapshot with { Duties = duties };
        });
        return snapshot;
    }

    /// <summary>Retainers in display order, or null while the game has not loaded the list.</summary>
    private static unsafe List<RetainerState>? ReadRetainers()
    {
        var manager = RetainerManager.Instance();
        if (manager is null || !manager->IsReady)
            return null;
        var list = new List<RetainerState>();
        for (var index = 0u; index < manager->GetRetainerCount(); index++)
        {
            var retainer = manager->GetRetainerBySortedIndex(index);
            if (retainer is null || retainer->RetainerId == 0)
                continue;
            list.Add(new RetainerState(retainer->Level, retainer->VentureId,
                retainer->VentureId > 0 ? FromUnix(retainer->VentureComplete) : null,
                retainer->MarketItemCount, retainer->MarketItemCount > 0 ? FromUnix(retainer->MarketExpire) : null));
        }
        return list;
    }

    /// <summary>Anonymous, stable key for the manual marks file: never the content id itself.</summary>
    internal static string Key(ulong contentId) => contentId == 0 ? ""
        : Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(contentId)))[..16].ToLowerInvariant();

    private static DateTimeOffset? FromUnix(long seconds) => seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static void Try(System.Action read)
    {
        try
        {
            read();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // This part is not readable with the running game version: its values stay unknown.
        }
    }
}
