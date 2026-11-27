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

    public Plugin(IDalamudPluginInterface pluginInterface, IFramework framework, IClientState client,
        IPlayerState player, IDataManager data, IGameInventory inventory, IUnlockState unlocks,
        IAetheryteList aetherytes, IPluginLog log)
    {
        var configDirectory = pluginInterface.GetPluginConfigDirectory();
        var catalog = new GameCatalog(data.GameData, SupplementalCatalog.FindInstalled(configDirectory),
            error => log.Warning(error, "Les données complémentaires d’Allagan Tools sont indisponibles."));
        var map = new GameMap(framework);
        var activityLog = new FileActivityLog(Path.Combine(configDirectory, "activites.json"));
        // Sheet data of the activity tracker, prepared once on the first activity command.
        var activityInputs = new Lazy<ActivityInputs>(() => PrepareActivities(catalog));
        var stop = stopping.Token;
        bridge = new TerminalBridge(Path.Combine(configDirectory, "terminal"));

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
            if (request.Version != 1 || request.Query is null || request.Query.Length > 250)
                return GuideReply.Error("Requête illisible ou version du terminal incompatible.");

            // Only read what the command needs: reading every quest flag is useless for a price check.
            var needsQuests = request.Mode is not ("objet" or "butin" or "vente" or "transfo");
            // "perso" reports everything, including quests.
            var needsTeleports = request.Mode is "zone" or "vol" or "carte";
            var needsFlight = request.Mode is "vol" or "carte";
            var needsActivities = Guide.ActivityModes.Contains(request.Mode);
            var needsHunts = request.Mode is "chasse" or "carte" || needsActivities;
            var jobs = catalog.Sheet<ClassJob>().Where(job => job.RowId > 0).ToArray();
            var huntOrderStarts = needsHunts
                ? catalog.Sheet<MobHuntOrderType>().ToDictionary(row => row.RowId, row => row.OrderStart.RowId)
                : null;

            // Game memory may only be read on the game thread: take a snapshot there, then work here.
            var character = framework.RunOnFrameworkThread(() =>
            {
                stop.ThrowIfCancellationRequested();
                return new LiveCharacter(framework, client, player, inventory, unlocks, stop,
                    needsQuests ? catalog.QuestIds : [],
                    needsTeleports ? aetherytes : null,
                    needsFlight ? catalog.Flights : null,
                    huntOrderStarts, jobs, needsActivities ? activityInputs.Value : null);
            }).WaitAsync(stop).GetAwaiter().GetResult();

            return new Guide(catalog, character, market, map, activityLog).Run(request);
        }
    }

    private static ActivityInputs PrepareActivities(GameCatalog catalog)
    {
        var roulettes = catalog.Sheet<ContentRoulette>()
            .Where(row => !row.Name.IsEmpty && row.IsInDutyFinder && !row.IsGoldSaucer && row.CompletionArrayIndex >= 0)
            .Select(row => row.RowId).ToArray();
        var followed = new HashSet<uint>([2, 4, 5, 9, 21, 26, 28, 29, 30, 37, 38]);
        var duties = catalog.Sheet<ContentFinderCondition>().Where(duty => !duty.Name.IsEmpty && followed.Contains(duty.ContentType.RowId)).ToArray();
        // The tomestone with a weekly cap is the most recent one.
        var limited = catalog.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0 && row.Tomestones.RowId > 0)
            .OrderByDescending(row => row.Tomestones.RowId).Select(row => row.Item.RowId).FirstOrDefault();
        return new ActivityInputs(roulettes, duties, limited, 0);
    }

    public void Dispose()
    {
        stopping.Cancel();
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
