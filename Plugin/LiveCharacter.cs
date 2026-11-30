// Snapshot of the logged-in character, taken on the game thread.
//
// Everything the guide needs is copied once when a request arrives, so the rest of the
// work can run on the background thread without touching game memory. The few values
// that cannot be copied cheaply (job levels, unlock flags) are read on demand through
// ReadLive, which hops back to the game thread.

using Dalamud.Game.Inventory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using MobHunt = FFXIVClientStructs.FFXIV.Client.Game.UI.MobHunt;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace GuideFFXIVTerminal;

internal sealed class LiveCharacter : ICharacter
{
    /// <summary>Containers counted when a command asks "how many do I have?" (quest items, recipes).</summary>
    private static readonly GameInventoryType[] CarriedContainers =
    [
        GameInventoryType.Inventory1, GameInventoryType.Inventory2, GameInventoryType.Inventory3,
        GameInventoryType.Inventory4, GameInventoryType.Crystals, GameInventoryType.KeyItems,
        // Gil, tomestones, seals: an exchange cost read without the activity snapshot showed 0 for 360 tomestones.
        GameInventoryType.Currency,
    ];

    /// <summary>Everything that can be sold, with the French label shown to the player.</summary>
    private static readonly (GameInventoryType Type, string Place)[] SellableContainers =
    [
        (GameInventoryType.Inventory1, "sacs"), (GameInventoryType.Inventory2, "sacs"),
        (GameInventoryType.Inventory3, "sacs"), (GameInventoryType.Inventory4, "sacs"),
        (GameInventoryType.Crystals, "cristaux"),
        (GameInventoryType.ArmoryMainHand, "arsenal"), (GameInventoryType.ArmoryOffHand, "arsenal"),
        (GameInventoryType.ArmoryHead, "arsenal"), (GameInventoryType.ArmoryBody, "arsenal"),
        (GameInventoryType.ArmoryHands, "arsenal"), (GameInventoryType.ArmoryLegs, "arsenal"),
        (GameInventoryType.ArmoryFeets, "arsenal"), (GameInventoryType.ArmoryEar, "arsenal"),
        (GameInventoryType.ArmoryNeck, "arsenal"), (GameInventoryType.ArmoryWrist, "arsenal"),
        (GameInventoryType.ArmoryRings, "arsenal"),
        (GameInventoryType.SaddleBag1, "sacoche"), (GameInventoryType.SaddleBag2, "sacoche"),
        (GameInventoryType.PremiumSaddleBag1, "sacoche premium"), (GameInventoryType.PremiumSaddleBag2, "sacoche premium"),
        // Retainer pages are only filled while a retainer's inventory has been opened this session.
        (GameInventoryType.RetainerPage1, "servant"), (GameInventoryType.RetainerPage2, "servant"),
        (GameInventoryType.RetainerPage3, "servant"), (GameInventoryType.RetainerPage4, "servant"),
        (GameInventoryType.RetainerPage5, "servant"), (GameInventoryType.RetainerPage6, "servant"),
        (GameInventoryType.RetainerPage7, "servant"), (GameInventoryType.RetainerCrystals, "servant"),
    ];

    private const uint FirstQuestRowId = 65_536;

    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IUnlockState unlocks;
    private readonly CancellationToken stop;
    private readonly ulong contentId;
    private readonly Dictionary<uint, byte> activeQuestSteps = [];
    private readonly HashSet<uint> completedQuests = [];
    private readonly Dictionary<uint, (int Rank, int Points)> reputations = [];
    private readonly Dictionary<uint, int> carried = [];
    private readonly Dictionary<uint, int> carriedHq = [];
    private readonly Dictionary<uint, int> jobLevels = [];
    private readonly Dictionary<uint, bool> unlockedJobs = [];
    private readonly List<uint> equippedItems = [];

    /// <param name="questIds">Quests whose completion flag must be read (empty to skip).</param>
    /// <param name="aetherytes">Teleport list, or null when the command does not need it.</param>
    /// <param name="flight">Aether current index, or null when the command does not need it.</param>
    /// <param name="huntOrderStarts">MobHuntOrderType row → first MobHuntOrder row, or null to skip hunts.</param>
    /// <param name="jobs">Every class and job, to read all levels at once (empty to skip).</param>
    /// <param name="activities">Inputs of the activity tracker, or null when the command does not need it.</param>
    internal unsafe LiveCharacter(IFramework framework, IClientState client, IPlayerState player,
        IGameInventory inventory, IUnlockState unlocks, CancellationToken stop, uint[] questIds,
        IAetheryteList? aetherytes, FlightIndex? flight, Dictionary<uint, uint>? huntOrderStarts, ClassJob[] jobs,
        ActivityInputs? activities = null, Func<string, object?>? readModule = null, string gameVersion = "",
        bool includeIdentity = false)
    {
        this.framework = framework;
        this.client = client;
        this.player = player;
        this.unlocks = unlocks;
        this.stop = stop;
        contentId = player.IsLoaded && client.IsLoggedIn ? player.ContentId : 0;
        var quests = QuestManager.Instance();
        if (contentId == 0 || quests is null)
            return;

        IsReady = true;
        CharacterName = includeIdentity ? player.CharacterName.ToString() : "";
        TerritoryId = client.TerritoryType;
        CurrentJobId = player.ClassJob.RowId;
        CurrentJobLevel = player.Level;
        HomeWorldId = player.HomeWorld.RowId;
        CurrentWorldId = player.CurrentWorld.RowId;
        ClientLanguage = client.ClientLanguage.ToString();
        GameVersion = gameVersion;
        FirstClassId = player.FirstClass.RowId;
        StartTownId = player.StartTown.RowId;

        ReadAccount();
        foreach (var job in jobs)
        {
            try
            {
                jobLevels[job.RowId] = player.GetClassJobLevel(job);
                unlockedJobs[job.RowId] = unlocks.IsClassJobUnlocked(job);
            }
            catch (Exception error) when (error is ArgumentException or IndexOutOfRangeException or InvalidOperationException)
            {
                // Some rows (e.g. unused classes) have no experience slot.
            }
        }
        ReadInventory(inventory);
        Stacks = ReadSellableStacks(inventory);
        // Worn gear is always read (a few slots): item fiches count it as owned.
        var equipped = inventory.GetInventoryItems(GameInventoryType.EquippedItems);
        if (!equipped.IsEmpty)
            EquippedMainHandId = equipped[0].BaseItemId;
        foreach (var slot in equipped)
            if (slot.BaseItemId > 0)
                equippedItems.Add(slot.BaseItemId);
        if (huntOrderStarts is not null)
            HuntBills = ReadHuntBills(huntOrderStarts);
        if (aetherytes is not null)
            UnlockedAetherytes = aetherytes.Where(entry => !entry.IsSharedHouse && !entry.IsApartment)
                .Select(entry => entry.AetheryteId).ToHashSet();
        if (flight is not null)
            (FlyingZones, AttunedCurrents) = ReadFlight(flight);
        if (questIds.Length > 0)
            ReadQuests(quests, inventory, questIds);
        if (activities is not null)
        {
            var region = player.HomeWorld.ValueNullable?.DataCenter.ValueNullable?.Region.RowId ?? 0;
            Activities = ActivityReader.Read(contentId, inventory, unlocks, GrandCompanyId ?? 0, activities with { Region = region });
        }
        CharacterKey = ActivityReader.Key(contentId);
        if (readModule is not null)
            ModuleSnapshot = readModule(CharacterKey);
    }

    public object? ModuleSnapshot { get; internal set; }
    public uint CurrentWorldId { get; }
    public string ClientLanguage { get; } = "";
    public string GameVersion { get; } = "";
    public string CharacterKey { get; } = "";
    public string CharacterName { get; } = "";

    public ActivitySnapshot? Activities { get; }

    public bool IsReady { get; }
    public uint TerritoryId { get; }
    public uint CurrentJobId { get; }
    public int CurrentJobLevel { get; }
    public uint HomeWorldId { get; }
    public uint FirstClassId { get; }
    public uint StartTownId { get; }
    public uint? EquippedMainHandId { get; private set; }
    public IReadOnlySet<uint> UnlockedAetherytes { get; } = new HashSet<uint>();
    public IReadOnlySet<uint> AttunedCurrents { get; } = new HashSet<uint>();
    public IReadOnlySet<uint> FlyingZones { get; } = new HashSet<uint>();
    public IReadOnlyList<InventoryStack> Stacks { get; } = [];
    public IReadOnlyList<HuntBill> HuntBills { get; } = [];
    public int MaxExpansion { get; private set; } = -1;
    public uint? GrandCompanyId { get; private set; }
    private readonly int[] grandCompanyRanks = new int[3];
    public int? GrandCompanyRank(uint company) => company is >= 1 and <= 3 && GrandCompanyId is not null ? grandCompanyRanks[company - 1] : null;

    public byte? Sequence(uint questId) => activeQuestSteps.TryGetValue(questId, out var step) ? step : null;
    public bool Completed(uint questId) => completedQuests.Contains(questId);
    public (int Rank, int Points)? Reputation(uint tribeId) => reputations.TryGetValue(tribeId, out var value) ? value : null;
    public int InventoryCount(uint itemId, bool hqOnly = false) => (hqOnly ? carriedHq : carried).GetValueOrDefault(itemId);

    public IReadOnlyDictionary<uint, int> JobLevels => jobLevels;
    public bool? ClassJobUnlocked(uint classJobId) => unlockedJobs.TryGetValue(classJobId, out var unlocked) ? unlocked : null;
    public IReadOnlyCollection<uint> EquippedItems => equippedItems;
    public bool CurrencyContainerRead => true;
    public int JobLevel(ClassJob job) => jobLevels.TryGetValue(job.RowId, out var level) ? level : ReadLive(() => player.GetClassJobLevel(job));
    public bool? RecipeUnlocked(Recipe recipe) => ReadLive<bool?>(() => unlocks.IsRecipeUnlocked(recipe));
    public bool? SecretBookUnlocked(SecretRecipeBook book) => ReadLive<bool?>(() => unlocks.IsSecretRecipeBookUnlocked(book));
    public bool? ItemUnlocked(Item item) => ReadLive<bool?>(() => unlocks.IsItemUnlockable(item) ? unlocks.IsItemUnlocked(item) : null);

    public bool? DutyUnlocked(ContentFinderCondition duty) => ReadLive<bool?>(() =>
        duty.Content.GetValueOrDefault<InstanceContent>() is { RowId: > 0 } instance ? unlocks.IsInstanceContentUnlocked(instance)
        : duty.Content.GetValueOrDefault<PublicContent>() is { RowId: > 0 } content ? unlocks.IsPublicContentUnlocked(content)
        : null);

    /// <summary>Owned expansion and Grand Company ranks. Plain field reads, no game function call.</summary>
    private unsafe void ReadAccount()
    {
        var state = GamePlayerState.Instance();
        if (state is null)
            return;
        MaxExpansion = state->MaxExpansion;
        GrandCompanyId = state->GrandCompany;
        for (var company = 0; company < grandCompanyRanks.Length; company++)
            grandCompanyRanks[company] = state->GCRanks[company];
    }

    private void ReadInventory(IGameInventory inventory)
    {
        foreach (var container in CarriedContainers)
            foreach (var slot in inventory.GetInventoryItems(container))
            {
                if (slot.BaseItemId == 0 || slot.Quantity <= 0)
                    continue;
                carried[slot.BaseItemId] = carried.GetValueOrDefault(slot.BaseItemId) + (int)slot.Quantity;
                if (slot.IsHq)
                    carriedHq[slot.BaseItemId] = carriedHq.GetValueOrDefault(slot.BaseItemId) + (int)slot.Quantity;
            }
    }

    internal static List<InventoryStack> ReadSellableStacks(IGameInventory inventory)
    {
        var stacks = new List<InventoryStack>();
        foreach (var (type, place) in SellableContainers)
            foreach (var slot in inventory.GetInventoryItems(type))
                if (slot.BaseItemId > 0 && slot.Quantity > 0)
                    stacks.Add(new InventoryStack(slot.BaseItemId, (int)slot.Quantity, slot.IsHq, place));
        return stacks;
    }

    /// <summary>
    /// Mark bills currently held. The MobHunt array index equals the MobHuntOrderType row id,
    /// and the held bill is MobHuntOrder row "OrderStart + ObtainedMarkId − 1".
    /// Only plain fields are read here: no game function is called.
    /// </summary>
    private static unsafe List<HuntBill> ReadHuntBills(Dictionary<uint, uint> orderStarts)
    {
        var bills = new List<HuntBill>();
        var hunt = MobHunt.Instance();
        if (hunt is null)
            return bills;
        for (var index = 0; index < MobHunt.MaxMarkIndex; index++)
        {
            var mark = hunt->ObtainedMarkId[index];
            if (mark == 0 || !hunt->IsMarkBillObtained(index) || !orderStarts.TryGetValue((uint)index, out var start))
                continue;
            var kills = new int[5];
            for (var target = 0; target < kills.Length; target++)
                kills[target] = hunt->CurrentKills[index][target];
            bills.Add(new HuntBill((uint)index, start + mark - 1u, kills));
        }
        return bills;
    }

    private (HashSet<uint> Flying, HashSet<uint> Attuned) ReadFlight(FlightIndex flight)
    {
        var flying = flight.Regions.Where(region => unlocks.IsAetherCurrentCompFlgSetUnlocked(region.Set))
            .Select(region => region.Set.RowId).ToHashSet();
        var attuned = flight.Regions.Where(region => !flying.Contains(region.Set.RowId))
            .SelectMany(region => region.Currents)
            .Where(current => unlocks.IsAetherCurrentUnlocked(current.Row))
            .Select(current => current.Row.RowId).ToHashSet();
        return (flying, attuned);
    }

    private unsafe void ReadQuests(QuestManager* quests, IGameInventory inventory, uint[] questIds)
    {

        var tribal = quests->BeastReputation;
        for (var index = 0; index < tribal.Length; index++)
            // The high bit flags a rank-up today and is not part of the rank.
            reputations[(uint)index + 1] = (tribal[index].Rank & 0x7F, tribal[index].Value);

        foreach (var quest in quests->NormalQuests)
            if (quest.QuestId != 0)
                activeQuestSteps.TryAdd(FirstQuestRowId + quest.QuestId, quest.Sequence);
        foreach (var id in questIds)
            if (QuestManager.IsQuestComplete(id))
                completedQuests.Add(id);
    }

    /// <summary>Reads a live value on the game thread, refusing if another character logged in meanwhile.</summary>
    private T ReadLive<T>(Func<T> read) => framework.RunOnFrameworkThread(() => Perf.OnGameThread(() =>
    {
        stop.ThrowIfCancellationRequested();
        if (!client.IsLoggedIn || !player.IsLoaded || player.ContentId != contentId)
            throw new InvalidOperationException(Loc.T("Le personnage a changé pendant la consultation."));
        return read();
    })).WaitAsync(stop).GetAwaiter().GetResult();
}
