// Entry point of the Dalamud plugin.
//
// The plugin never draws any window. It waits for request files written by the
// `ffxiv-guide` terminal command, answers them on a low-priority background thread,
// and writes the answer back as a JSON file (see TerminalBridge).

using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

public sealed class Plugin : IDalamudPlugin
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(350);

    private readonly TerminalBridge bridge;
    private readonly UniversalisMarket market = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Thread listener;
    private readonly Perf perf;
    private readonly InventoryHighlighter highlighter;
    private readonly GrandCompanyListHighlighter supplyHighlighter;
    private readonly FarmTicker farm;
    private readonly IDalamudPluginInterface plugin;

    public Plugin(IDalamudPluginInterface pluginInterface, IFramework framework, IClientState client,
        IPlayerState player, IDataManager data, IGameInventory inventory, IUnlockState unlocks,
        IAetheryteList aetherytes, IPluginLog log, IAddonLifecycle lifecycle, IGameGui gui, IDtrBar dtrBar)
    {
        var configDirectory = pluginInterface.GetPluginConfigDirectory();
        var catalog = new GameCatalog(data.GameData, SupplementalCatalog.FindInstalled(configDirectory),
            error => log.Warning(error, "Les données complémentaires d’Allagan Tools sont indisponibles."));
        var map = new GameMap(framework);
        perf = new Perf(framework);
        highlighter = new InventoryHighlighter(lifecycle, inventory, gui, catalog);
        // Farm mode: bar entry + colours in the Grand Company expert delivery list (see Modules/Farm).
        supplyHighlighter = new GrandCompanyListHighlighter(lifecycle, gui, inventory);
        farm = new FarmTicker(framework, dtrBar, inventory, client, player, log, catalog, configDirectory);
        var activityLog = new FileActivityLog(Path.Combine(configDirectory, "activites.json"));
        // Sheet data of the activity tracker, prepared once on the first activity command.
        var activityInputs = new Lazy<ActivityInputs>(() => PrepareActivities(catalog));
        var stop = stopping.Token;
        var gameVersion = data.GameData.Repositories.TryGetValue("ffxiv", out var repository) ? repository.Version ?? "" : "";
        bridge = new TerminalBridge(Path.Combine(configDirectory, "terminal"), Identity(pluginInterface, gameVersion));
        plugin = pluginInterface;

        // A dedicated low-priority thread: the guide never competes with the game for CPU time.
        // It sleeps between polls and only works for the few milliseconds a request takes.
        listener = new Thread(Listen) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "GuideFFXIVTerminal" };
        listener.Start();

        void Listen()
        {
            try
            {
                while (!stop.WaitHandle.WaitOne(PollInterval))
                {
                    try
                    {
                        bridge.Poll(Answer, error => log.Error(error, "La consultation terminal a échoué."), stop);
                    }
                    catch (IOException error)
                    {
                        log.Warning(error, "Le dialogue avec le terminal est temporairement indisponible.");
                    }
                    catch (UnauthorizedAccessException error)
                    {
                        log.Warning(error, "Le dossier de dialogue avec le terminal est inaccessible.");
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException && stop.IsCancellationRequested)
            {
                // The plugin is unloading. The game thread must never wait for this thread.
            }
        }

        GuideReply Answer(GuideRequest request)
        {
            Loc.Lang = Loc.Normalize(request.Langue);
            if (request.Version != 1 || request.Query is null || request.Query.Length > 250)
                return GuideReply.Error(Loc.T("Requête illisible ou version du terminal incompatible."));
            if (request.Mode == "perf")
                return perf.Run(request);
            var total = System.Diagnostics.Stopwatch.StartNew();
            var heldBefore = Perf.Held;

            // Only read what the command needs: reading every quest flag is useless for a price check.
            var module = GuideModules.For(request.Mode);
            // `objet` is not a module, but it shows where the item is kept, which needs the inventory snapshot.
            var reader = module ?? (request.Mode == "objet" ? GuideModules.For("inventaire") : null);
            var moduleNeeds = module?.Needs(request) ?? ModuleNeeds.None;
            var needsQuests = module is null ? request.Mode is not ("objet" or "butin" or "vente" or "transfo") : moduleNeeds.HasFlag(ModuleNeeds.Quests);
            // "perso" reports everything, including quests.
            var needsTeleports = request.Mode is "zone" or "vol" or "carte" || moduleNeeds.HasFlag(ModuleNeeds.Teleports);
            var needsFlight = request.Mode is "vol" or "carte" || moduleNeeds.HasFlag(ModuleNeeds.Flight);
            var needsActivities = Guide.ActivityModes.Contains(request.Mode) || moduleNeeds.HasFlag(ModuleNeeds.Activities);
            var needsHunts = request.Mode is "chasse" or "carte" || needsActivities || moduleNeeds.HasFlag(ModuleNeeds.Hunts);
            var includeIdentity = request.Mode == "perso" && request.Flag("identite");
            var jobs = catalog.Sheet<ClassJob>().Where(job => job.RowId > 0).ToArray();
            // Indexes are built here, on this low-priority thread, never on the game thread.
            // The shared lazy indexes are not thread-safe: build them under the same lock as the cache builder.
            uint[] questIds;
            FlightIndex? flights;
            ActivityInputs? activities;
            Dictionary<uint, uint>? huntOrderStarts;
            lock (GuideModules.RunLock)
            {
                reader?.Prepare(catalog, request);
                questIds = needsQuests ? catalog.QuestIds : [];
                flights = needsFlight ? catalog.Flights : null;
                activities = needsActivities ? activityInputs.Value : null;
                huntOrderStarts = needsHunts
                    ? catalog.Sheet<MobHuntOrderType>().ToDictionary(row => row.RowId, row => row.OrderStart.RowId)
                    : null;
            }

            // Game memory may only be read on the game thread: take a snapshot there, then work here.
            var character = framework.RunOnFrameworkThread(() =>
            {
                stop.ThrowIfCancellationRequested();
                return Perf.OnGameThread(() => new LiveCharacter(framework, client, player, inventory, unlocks, stop,
                    questIds,
                    needsTeleports ? aetherytes : null,
                    flights,
                    huntOrderStarts, jobs, activities,
                    reader is null or ISteppedReader ? null : key => reader.ReadGame(new GameReadContext(catalog, unlocks, player, client, inventory, key, configDirectory), request),
                    gameVersion, includeIdentity));
            }).WaitAsync(stop).GetAwaiter().GetResult();

            // Long reads: one small part per frame, each checking that the same character is still logged in.
            if (reader is ISteppedReader stepped)
            {
                var parts = new List<object?>();
                foreach (var step in stepped.Steps(catalog, request))
                    parts.Add(framework.RunOnFrameworkThread(() => Perf.OnGameThread(() =>
                    {
                        stop.ThrowIfCancellationRequested();
                        if (!client.IsLoggedIn || ActivityReader.Key(player.ContentId) != character.CharacterKey)
                            throw new InvalidOperationException("Le personnage a changé pendant la consultation.");
                        return stepped.ReadStep(new GameReadContext(catalog, unlocks, player, client, inventory, character.CharacterKey, configDirectory), step);
                    })).WaitAsync(stop).GetAwaiter().GetResult());
                character.ModuleSnapshot = stepped.Combine(parts);
            }

            // One guide at a time: the background cache builder and terminal requests share the same indexes.
            try
            {
                // The colour plans made by this request belong to this character.
                HighlightPlan.Requester.Value = character.CharacterKey;
                lock (GuideModules.RunLock)
                    return new Guide(catalog, character, market, map, activityLog, storage: configDirectory).Run(request);
            }
            finally
            {
                HighlightPlan.Requester.Value = null;
                perf.Record(request.Mode, (Perf.Held - heldBefore).TotalMilliseconds, total.Elapsed.TotalMilliseconds);
            }
        }
    }

    /// <summary>What the terminal needs to detect a stale plugin: loaded version, DLL path and its time at load.</summary>
    private static string Identity(IDalamudPluginInterface pluginInterface, string gameVersion)
    {
        var dll = pluginInterface.AssemblyLocation;
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "",
            dll = dll.FullName,
            // FileInfo caches its attributes: Dalamud keeps the one from the first scan, so refresh it.
            dllTime = Refreshed(dll).Exists ? new DateTimeOffset(dll.LastWriteTimeUtc).ToUnixTimeSeconds() : 0,
            started = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            game = gameVersion,
            dev = pluginInterface.IsDev,
        });
    }

    private static FileInfo Refreshed(FileInfo file)
    {
        file.Refresh();
        return file;
    }

    private static ActivityInputs PrepareActivities(GameCatalog catalog)
    {
        var roulettes = catalog.Sheet<ContentRoulette>()
            .Where(row => !row.Name.IsEmpty && row.IsInDutyFinder && !row.IsGoldSaucer && row.CompletionArrayIndex >= 0)
            .Select(row => row.RowId).ToArray();
        var duties = catalog.Sheet<ContentFinderCondition>().Where(duty => !duty.Name.IsEmpty && duty.Content.RowId > 0).ToArray();
        return new ActivityInputs(roulettes, duties, ActivityCatalog.LimitedTomestone(catalog), 0,
            ActivityCatalog.CurrencyItems(catalog).Select(item => item.RowId).ToArray(),
            catalog.Sheet<ContentsNote>().Where(row => !row.Name.IsEmpty).Select(row => row.RowId).ToArray(),
            catalog.Sheet<Mount>().Where(row => row.Icon > 0 && !row.Singular.IsEmpty).ToArray(),
            catalog.Sheet<Companion>().Where(row => row.Icon > 0 && !row.Singular.IsEmpty).ToArray(),
            catalog.Sheet<Orchestrion>().Where(row => !row.Name.IsEmpty).ToArray(),
            catalog.Sheet<TripleTriadCard>().Where(row => !row.Name.IsEmpty).ToArray(),
            catalog.Sheet<AozAction>().Where(row => row.RowId > 0 && row.Action.RowId > 0).ToArray(),
            catalog.Sheet<Adventure>().Where(row => !row.Name.IsEmpty).ToArray(),
            catalog.Sheet<Achievement>().Where(row => !row.Name.IsEmpty).ToArray());
    }

    public void Dispose()
    {
        stopping.Cancel();
        // Stop the background cache builder too, and give it a moment to leave.
        if (StaticCache.CancelRunning())
            StaticCache.WaitStopped(TimeSpan.FromSeconds(2));
        perf.Dispose();
        farm.Dispose();
        supplyHighlighter.Dispose();
        highlighter.Dispose();
        try
        {
            bridge.Dispose();
            market.Dispose();
        }
        finally
        {
            // The listener exits on its next wake-up; the game does not wait for it.
            if (!listener.IsAlive)
                stopping.Dispose();
        }
    }
}
