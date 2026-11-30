using GuideFFXIVTerminal;
using Lumina;
using Lumina.Excel.Sheets;
using System.Globalization;
using System.Text.RegularExpressions;

var graph = new QuestGraph(new[]
{
    new QuestNode(1, "Départ", 1, [], false, 1),
    new QuestNode(2, "Branche A", 1, [1], false, 2),
    new QuestNode(3, "Branche B", 1, [1], false, 3),
    new QuestNode(4, "Fin", 1, [2, 3], true, 4),
    new QuestNode(5, "Autre série", 2, [4], false, 5),
});
Check(graph.Chain(2).SequenceEqual(new uint[] { 1, 2, 3, 4 }), "la suite inclut les branches du même genre");
var route = graph.Requirements(4, id => id == 1 || id == 3);
Check(route.Required.Count == 0 && route.Alternatives.Count == 0, "une alternative déjà terminée suffit");
route = graph.Requirements(4, id => id == 1);
Check(route.Required.Count == 0 && route.Alternatives[0].SequenceEqual(new uint[] { 2, 3 }), "les choix ne deviennent pas des obligations");
route = graph.Requirements(5, _ => false);
Check(route.Required.SequenceEqual(new uint[] { 1, 4 }), "le prérequis commun doit précéder la fin");
Check(QuestGraph.Normalize(" L’Île-du Trésor ! ") == "l ile du tresor", "recherche sans accents");
Console.WriteLine("Graphe de quêtes : 5 vérifications OK.");

if (args.Length == 0) return;
using var game = new GameData(args[0]);
var supplementalPath = args.Length == 4 && args[1] == "bridge" ? args[3] :
    args.Length == 2 ? args[1] : null;
var catalog = new GameCatalog(game, supplementalPath);
var character = new TestCharacter();
var guide = new GuideFFXIVTerminal.Guide(catalog, character);
if (args.Length >= 3 && args[1] == "bridge")
{
    using var bridge = new TerminalBridge(args[2]);
    var until = DateTime.UtcNow.AddSeconds(40);
    while (DateTime.UtcNow < until)
    {
        bridge.Poll(guide.Run, error => Console.Error.WriteLine(error));
        Thread.Sleep(25);
    }
    return;
}

var tribalCharacter = new TestCharacter
{
    CurrentJobLevel = 100,
    CompletedQuests = new HashSet<uint> { 66911, 66857 },
    Reputations = new() { [4] = (1, 149), [3] = (1, 0) },
};
var tribalGuide = new GuideFFXIVTerminal.Guide(catalog, tribalCharacter);
var sahuagin = tribalGuide.Run(new(1, "quete", "Le démon des mers"));
Check(sahuagin.Lines[0].Contains("bloquée") && sahuagin.Lines.Any(line => line.Contains("Sahuagins") && line.Contains("149/150") && line.Contains("manque 1 point")),
    "Le démon des mers doit être bloquée à 149/150 : " + string.Join(" | ", sahuagin.Lines));
var kobold = tribalGuide.Run(new(1, "quete", "Sabotage à la kobolde"));
Check(kobold.Lines[0].Contains("bloquée") && kobold.Lines.Any(line => line.Contains("Kobolds") && line.Contains("0/150")),
    "Sabotage doit vérifier sa propre réputation : " + string.Join(" | ", kobold.Lines));
var tribalZone = tribalGuide.Run(new(1, "zone", "Noscea occidentale"));
Check(tribalZone.Lines.Any(line => line.Contains("Le démon des mers") && line.Contains("bloquée"))
    && tribalZone.Lines.Any(line => line.Contains("149/150")), "le filtre de zone montre le blocage tribal");
var tribalSeries = tribalGuide.Run(new(1, "suite", "Le démon des mers"));
Check(tribalSeries.Lines.Any(line => line.Contains("Le démon des mers") && line.Contains("bloquée")), "la suite montre le blocage tribal");
tribalCharacter.Reputations[4] = (1, 150);
tribalGuide = new GuideFFXIVTerminal.Guide(catalog, tribalCharacter); // one Guide per request, as in the plugin
sahuagin = tribalGuide.Run(new(1, "quete", "Le démon des mers"));
Check(sahuagin.Lines[0].EndsWith("accessible"), "150/150 suffit au rang 1 : " + string.Join(" | ", sahuagin.Lines));
tribalCharacter.Reputations[4] = (0, 0);
tribalGuide = new GuideFFXIVTerminal.Guide(catalog, tribalCharacter); // one Guide per request, as in the plugin
sahuagin = tribalGuide.Run(new(1, "quete", "Le démon des mers"));
Check(sahuagin.Lines[0].Contains("bloquée") && sahuagin.Lines.Any(line => line.Contains("rang 1") && line.Contains("rang actuel 0")), "le rang minimum est obligatoire");
tribalCharacter.Reputations.Remove(4);
tribalGuide = new GuideFFXIVTerminal.Guide(catalog, tribalCharacter); // one Guide per request, as in the plugin
sahuagin = tribalGuide.Run(new(1, "quete", "Le démon des mers"));
Check(sahuagin.Lines[0].Contains("à confirmer") && sahuagin.Lines.Any(line => line.Contains("150")), "une réputation non lue reste inconnue");
var intro = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter { CurrentJobLevel = 100, CompletedQuests = new HashSet<uint> { 66910 } })
    .Run(new(1, "quete", "Frai et frères"));
Check(intro.Lines[0].EndsWith("accessible"), "la quête d’introduction ne demande pas déjà d’avoir une réputation");
Console.WriteLine("Réputation tribale : 8 vérifications OK.");

var example = new TestCharacter { CurrentJobLevel = 86, CompletedQuests = new HashSet<uint> { 65756, 66969 } };
var examples = new GuideFFXIVTerminal.Guide(catalog, example);
var hawthorne = examples.Run(new(1, "quete", "65757"));
// Real conditions (Garland Tools, xivapi): level 15 on a combat job + any one of the three city leve quests.
Check(hawthorne.Lines[0].EndsWith("accessible") && hawthorne.Lines.Any(line => line.Contains("Qina Lyehga") && line.Contains("Forêt de l'est") && line.Contains("X 17.2")),
    "le mandat de Hawthorne est accessible avec un des trois mandats d’initiation et indique Qina dans la Forêt de l’est : " + string.Join(" | ", hawthorne.Lines));
var hawthorneLocked = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter()).Run(new(1, "quete", "65757"));
Check(hawthorneLocked.Lines[0].Contains("bloquée") && hawthorneLocked.Lines.Any(line => line.Contains("une des quêtes prérequises")),
    "Hawthorne continue à vérifier les mandats d’initiation alternatifs : " + string.Join(" | ", hawthorneLocked.Lines));
var firstZodiac = examples.Run(new(1, "quete", "66971"));
Check(firstZodiac.Lines[0].Contains("bloquée") && firstZodiac.Lines.Any(line => line.Contains("relique zénithéenne"))
    && firstZodiac.Lines.Any(line => line.Contains("Restauration du Thyrse")), "L’âme des armes vérifie la restauration et la relique équipée : " + string.Join(" | ", firstZodiac.Lines));
var zenith = new TestCharacter { CurrentJobLevel = 86, CompletedQuests = new HashSet<uint> { 66656 }, EquippedMainHandId = 6257 };
Check(new GuideFFXIVTerminal.Guide(catalog, zenith).Run(new(1, "quete", "66971")).Lines[0].EndsWith("accessible"),
    "une véritable relique Zenith équipée et une restauration achevée ouvrent la quête");
var finalZodiac = examples.Run(new(1, "quete", "65897"));
Check(finalZodiac.Lines[0].Contains("bloquée") && new uint[] { 65893, 65894, 65895, 65896 }
    .All(id => finalZodiac.Lines.Any(line => line.Contains($"[#{id}]"))), "Gerolt exige les quatre quêtes du Zodiaque");
var servant = examples.Run(new(1, "quete", "66968"));
Check(servant.Lines[0].Contains("exclue") && servant.Lines.Any(line => line.Contains("Limsa Lominsa")),
    "une variante de Chevalier servant disparaît des objectifs et sa fiche explique le choix");
var oldGridania = examples.Run(new(1, "zone", "Vieille Gridania", "bleue"));
Check(!oldGridania.Lines.Any(line => line.Contains("[#67084]"))
    && examples.Run(new(1, "quete", "67084")).Lines.Any(line => line.Contains("événement saisonnier")),
    "les saisonnières disparaissent du bilan mais restent consultables par nom ou ID");
var newGridania = examples.Run(new(1, "zone", "Nouvelle Gridania", "bleue"));
Check(!newGridania.Lines.Any(line => line.Contains("[#66968]")), "les variantes écartées ne sont plus des quêtes restantes");

var index = catalog.BuildGraph();
var chain = catalog.JournalGroups(index).Where(group => group.Name.Contains("Hildibrand", StringComparison.OrdinalIgnoreCase)).ToArray();
Check(chain.Length > 0, "les séries Hildibrand sont disponibles dans les données FR");
var treasure = guide.Run(new(1, "objectif", "cartes au trésor 70"));
Check(treasure.Ok && treasure.Lines.Any(x => x.Contains("gagana", StringComparison.OrdinalIgnoreCase))
    && treasure.Lines.Any(x => x.Contains("gazelle", StringComparison.OrdinalIgnoreCase) && x.Contains("inventaire 1")), "les deux cartes niveau 70 et l’inventaire");
// 66747 is at sequence 1: its current objective is the step completing at 1 (the miner in Eastern La Noscea);
// Ealdwine is the sequence 2 step (the old expectation was written on the off-by-one objective).
Check(treasure.Lines.Any(x => x.Contains("Parler au mineur acharné", StringComparison.Ordinal) && x.Contains("Noscea orientale", StringComparison.Ordinal)), "objectif actif en français");
var quest = catalog.Sheet<Quest>().GetRow(66747);
Check(catalog.StartingPoint(quest) is {} location && location.Contains("21.1") && location.Contains("H'loonh"), "PNJ et coordonnées à Port-aux-Vins");
var series = guide.Run(new(1, "suite", "Hildibrand"));
Check(series.Ok && series.Lines.Any(x => x.Contains("en cours")) && series.Lines.Any(x => x.Contains("Restantes hors journal")), "une suite annonce la quête active et les suivantes");
var blueZone = guide.Run(new(1, "zone", "Noscea orientale", "bleue"));
Check(blueZone.Ok && blueZone.Lines.Any(line => line.Contains("[bleue · en cours]") && line.Contains("La joie de la chasse aux trésors")),
    string.Join(Environment.NewLine, blueZone.Lines));
Check(blueZone.Lines.Any(line => line.Contains("Port-aux-Vins") && line.Contains("TP disponible"))
    && blueZone.Lines.Any(line => line.Contains("Costa del Sol") && line.Contains("à harmoniser")),
    "les deux éthérites de la zone sont distinguées avec leur état");
Check(!blueZone.Lines.Any(line => line.Contains("Mandataire de Costa del Sol")), "une quête terminée n’est pas comptée");
var redZone = guide.Run(new(1, "zone", "", "rouge"));
Check(redZone.Ok && redZone.Lines.Any(line => line.Contains("Le cœur et les lames") && line.Contains("bloquée"))
    && redZone.Lines.Any(line => line.Contains("quête prérequise")) && !redZone.Lines.Any(line => line.Contains("[bleue · en cours]")),
    string.Join(Environment.NewLine, redZone.Lines));
Check(redZone.Lines.Any(line => line.Contains("[bleue · bloquée] Le cœur et les lames"))
    && redZone.Lines.Any(line => line.Contains("[non bleue · bloquée] Le crapaud crapuleux")),
    "la vue rouge distingue les icônes d’origine des deux quêtes bloquées");
var byTeleport = guide.Run(new(1, "zone", "", "bleue", "Costa del Sol"));
Check(byTeleport.Ok && byTeleport.Lines.Any(line => line.Contains("Une affaire tentaculaire"))
    && !byTeleport.Lines.Any(line => line.Contains("La joie de la chasse aux trésors")),
    string.Join(Environment.NewLine, byTeleport.Lines));
var scope = new GuideFFXIVTerminal.QuestAvailability(catalog, character);
var blueTotals = catalog.Zones.Quests(137).Where(row => row.Blue && InProgressScope(row.Quest, character, scope)).ToArray();
var blueDone = blueTotals.Count(row => character.Completed(row.Quest.RowId));
Check(blueZone.Lines.Any(line => line.StartsWith($"Progression — {blueDone}/{blueTotals.Length} terminées"))
    && blueZone.Lines.Any(line => line.Contains("accessibles") && line.Contains("bloquées") && line.Contains("en cours") && line.Contains("à confirmer")),
    "la part terminée et les quatre états restants sont affichés pour les quêtes bleues");
Check(redZone.Lines.Any(line => line.Contains("Il ne suffira pas d'un signe") && line.Contains("bloquée"))
    && redZone.Lines.Any(line => line.Contains("Suite") && line.Contains("Il ne suffira pas d'un signe"))
    && redZone.Lines.Any(line => line.Contains("quête prérequise") && line.Contains("Le cœur et les lames")),
    "la suite verrouillée reste visible avec le prérequis et le nom de la prochaine quête de la série");
var easternTeleports = catalog.Zones.TeleportsFor(137).ToArray();
var costaTotals = blueTotals.Where(row => ZoneIndex.Nearest(row.Start, easternTeleports)?.Name == "Costa del Sol").ToArray();
var costaDone = costaTotals.Count(row => character.Completed(row.Quest.RowId));
Check(costaTotals.Length < blueTotals.Length && byTeleport.Lines.Any(line => line.StartsWith($"Progression — {costaDone}/{costaTotals.Length} terminées")),
    "le filtre éthérite s'applique aussi au dénominateur du bilan");
var globalProgress = guide.Run(new(1, "zone", "toutes"));
var globalTotals = catalog.Sheet<Quest>().Where(row => row.RowId >= 65_536 && row.Name.ExtractText().Length > 0
    && InProgressScope(row, character, scope) && (row.IssuerLocation.ValueNullable?.Territory.RowId > 0 || row.JournalGenre.RowId > 0)).ToArray();
var globalDone = globalTotals.Count(row => character.Completed(row.RowId));
Check(globalProgress.Ok && globalProgress.Lines.Any(line => line.StartsWith($"Progression — {globalDone}/{globalTotals.Length} terminées"))
    && globalProgress.Lines.Any(line => line.StartsWith("Noscea orientale — ") && line.Contains("accessibles") && line.Contains("bloquées"))
    && globalProgress.Lines.Any(line => line.StartsWith("Lieu de départ indéterminé — ")),
    "le bilan global inclut les quêtes uniques des zones et les séries dont le lieu est indéterminé");
CheckPercentages(blueZone, blueDone, blueTotals.Length);
CheckPercentages(globalProgress, globalDone, globalTotals.Length);
CheckBlockedSplit(redZone, false);
CheckBlockedSplit(globalProgress, false);
CheckBlockedSplit(blueZone, true);
var city = guide.Run(new(1, "zone", "Vieille Gridania", "bleue"));
Check(city.Ok && city.Lines.Any(line => line.Contains("Nouvelle Gridania") && line.Contains("réseau urbain")),
    "l’éthérite principale dessert les deux parties de Gridania");
var ambiguousZone = guide.Run(new(1, "zone", "Noscea", "bleue"));
Check(!ambiguousZone.Ok && ambiguousZone.Lines.Any(line => line.Contains("Noscea orientale")), "une zone ambiguë propose les noms précis");
var allFieldCurrents = catalog.Flights.Regions.SelectMany(region => region.Currents).Where(row => row.QuestId == 0).ToArray();
Console.WriteLine($"Vents sur le terrain localisés : {allFieldCurrents.Count(row => row.Location.HasValue)}/{allFieldCurrents.Length} dans {catalog.Flights.Regions.Length} groupes de vol.");
var flights = guide.Run(new(1, "vol", ""));
Check(flights.Ok && flights.Lines.Any(line => line.Contains("Steppe d’Azim") || line.Contains("Steppe d'Azim"))
    && !flights.Lines.Any(line => line.Contains("A Realm Reborn")), string.Join(Environment.NewLine, flights.Lines));
var steppe = guide.Run(new(1, "vol", "steppe d'azim"));
Check(steppe.Ok && steppe.Lines.Any(line => line.Contains("vents du terrain 2/4 obtenus") && line.Contains("quêtes de vol 1/5 faites") && line.Contains("4 restantes, dont 3 bleues")),
    string.Join(Environment.NewLine, steppe.Lines));
Check(steppe.Lines.Any(line => line.Contains("#2818212") && line.Contains("X 23.6") && line.Contains("Y 20.5"))
    && !steppe.Lines.Any(line => line.Contains("#2818208")), "les vents déjà obtenus sont exclus et les manquants ont les bonnes coordonnées");
Check(steppe.Lines.Any(line => line.Contains("Épopée") && line.Contains("#68052"))
    && steppe.Lines.Any(line => line.Contains("Quêtes bleues restantes dans la zone")) &&
    !steppe.Lines.Any(line => line.Contains("#68296")), "épopée, bleues du vol et total des bleues de la zone restent identifiables");
var here = guide.Run(new(1, "vol", "ici"));
Check(here.Ok && here.Lines.Any(line => line.Contains("Noscea orientale") && line.Contains("vol débloqué")),
    string.Join(Environment.NewLine, here.Lines));
var startingPlayer = new TestCharacter
{
    FlyingZones = new HashSet<uint>(),
    CompletedQuests = new HashSet<uint>(),
};
var startFlight = new GuideFFXIVTerminal.Guide(catalog, startingPlayer).Run(new(1, "vol", "Noscea orientale"));
Check(startFlight.Ok && startFlight.Lines.Any(line => line.Contains("vol à débloquer"))
    && startFlight.Lines.Any(line => line.Contains("vents du terrain 0/0 obtenus") && line.Contains("quêtes de vol 0/1 faites"))
    && startFlight.Lines.Any(line => line.Contains("#70058")), string.Join(Environment.NewLine, startFlight.Lines));
var ore = guide.Run(new(1, "objet", "Minerai de cuivre"));
Check(ore.Ok && ore.Lines.Any(x => x.Contains("Récolte")), string.Join(Environment.NewLine, ore.Lines));
var fish = guide.Run(new(1, "objet", "Gobie de Merlthor"));
Check(fish.Ok && fish.Lines.Any(x => x.StartsWith("Pêche :") && x.Contains("Limsa Lominsa")),
    string.Join(Environment.NewLine, fish.Lines));
var ingot = guide.Run(new(1, "objet", "Lingot de cuivre"));
Check(ingot.Ok && ingot.Lines.Any(x => x.Contains("Recette")) && ingot.Lines.Any(x => x.Contains("manque")), string.Join(Environment.NewLine, ingot.Lines));
var mount = guide.Run(new(1, "objectif", "licorne"));
Check(mount.Ok && mount.Lines.Any(x => x.Contains("Monture", StringComparison.Ordinal)) && mount.Lines.Any(x => x.Contains("Sifflet de licorne")),
    "une monture se résout vers son objet de déblocage");
var minion = guide.Run(new(1, "objectif", "Bombino"));
Check(minion.Ok && minion.Lines.Any(x => x.Contains("Mascotte", StringComparison.Ordinal)),
    "nom d’une mascotte résolu vers son objet");
var unlocked = guide.Run(new(1, "objectif", "Sastasha"));
Check(unlocked.Ok && unlocked.Lines.Any(x => x.Contains("débloqué")), string.Join(Environment.NewLine, unlocked.Lines));
if (supplementalPath is not null)
{
    var missionLoot = guide.Run(new(1, "butin", "Sastasha"));
    Check(missionLoot.Ok && missionLoot.Lines.Any(line => line.Contains("Trancheur")) && missionLoot.Lines.Any(line => line.Contains("capitaine Madison"))
        && missionLoot.Lines.Any(line => line.Contains("Celata pillée") && line.Contains("désync possible")),
        "Sastasha présente les coffres par boss et les objets récupérables en désynchronisé");
    var bossLoot = guide.Run(new(1, "butin", "Denn dent-d'orque"));
    Check(bossLoot.Ok && bossLoot.Lines.Any(line => line.Contains("Carte Sahuagin") && line.Contains("désync à confirmer"))
        && !bossLoot.Lines.Any(line => line.Contains("capitaine Madison")), "la recherche par boss isole son butin et conserve les cas incertains");
    var filteredBoss = guide.Run(new(1, "butin", "Madison", Mission: "Sastasha"));
    Check(filteredBoss.Ok && filteredBoss.Lines.Any(line => line.Contains("capitaine Madison"))
        && !filteredBoss.Lines.Any(line => line.Contains("Trancheur")), "la mission lève l’ambiguïté et conserve le combat demandé");
    var syncedLoot = guide.Run(new(1, "butin", "Alexandrie"));
    Check(syncedLoot.Ok && syncedLoot.Lines.Any(line => line.Contains("désync indisponible"))
        && syncedLoot.Lines.Any(line => line.Contains("[#") && line.Contains("coffre de boss")),
        "la mission sans accès désynchronisé indique la restriction et présente ses coffres");
    var dungeonDrop = guide.Run(new(1, "objet", "Celata pillée"));
    Check(dungeonDrop.Ok && dungeonDrop.Lines.Any(line => line.Contains("Butin d’instance : Sastasha") && line.Contains("coffre")),
        string.Join(Environment.NewLine, dungeonDrop.Lines));
    var mobDrop = guide.Run(new(1, "objet", "Jarret de raptor"));
    Check(mobDrop.Ok && mobDrop.Lines.Any(line => line.StartsWith("Butin de monstre") && line.Contains("raptor", StringComparison.OrdinalIgnoreCase)),
        string.Join(Environment.NewLine, mobDrop.Lines));
    var fateDrop = guide.Run(new(1, "objet", "Âtma de la vierge"));
    Check(fateDrop.Ok && fateDrop.Lines.Any(line => line.Contains("ALÉA : La partie de chasse")),
        string.Join(Environment.NewLine, fateDrop.Lines));
    var venture = guide.Run(new(1, "objet", "Miel"));
    Check(venture.Ok && venture.Lines.Any(line => line.StartsWith("Mission de servant")),
        string.Join(Environment.NewLine, venture.Lines));
    Check(!AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "LuminaSupplemental.Excel"),
        "le mod lit les ressources sans charger le code d’Allagan Tools");
    var questItems = guide.Run(new(1, "quete", "Des plumes plus fortes que les épées"));
    Check(questItems.Ok && questItems.Lines.Any(line => line.Contains("Plume de corbeau") && line.Contains("×10") && line.Contains("manque 8")),
        string.Join(Environment.NewLine, questItems.Lines));
    var hqQuest = guide.Run(new(1, "quete", "65587"));
    Check(hqQuest.Ok && hqQuest.Lines.Any(line => line.Contains("HQ [#5280]") && line.Contains("inventaire 0 · manque 1")),
        "la qualité normale ne compte pas pour un objet requis en HQ");
    var missing = new GuideFFXIVTerminal.Guide(new GameCatalog(game, supplementalPath + ".missing"), character)
        .Run(new(1, "objet", "Celata pillée"));
    Check(missing.Ok && missing.Lines.Any(line => line.Contains("Source d’origine inconnue")),
        "le catalogue de base fonctionne seul");
    Console.WriteLine("Données Allagan Tools : donjon, monstre, ALÉA et objets de quête vérifiés.");
}
// --- 0.7: starting class/city, per-expansion totals, map, hunts, market ---
// Class paths: ClsXxx000/001/002 is the starting-class path (the quest asks to be that class);
// ClsXxx999 ("Premiers pas à la guilde…") then 998/100/997 is the path for a class joined later.
var conjurer = new TestCharacter { CurrentJobId = 6, CurrentJobLevel = 30, Levels = new() { [6] = 30 }, FirstClass = 6, StartTown = 2,
    CompletedQuests = new HashSet<uint> { 65575, 65660 } };
var conjurerGuide = new GuideFFXIVTerminal.Guide(catalog, conjurer);
Check(conjurerGuide.Run(new(1, "quete", "65559")).Lines[0].Contains("exclue (autre départ"), "La voie de l’hast (parcours de départ) est réservée aux personnages qui ont commencé maître d’hast");
Check(conjurerGuide.Run(new(1, "quete", "65643")).Lines[0].Contains("exclue (autre départ"), "Bienvenue à Limsa Lominsa est réservée aux départs de Limsa");
Check(conjurerGuide.Run(new(1, "quete", "65571")).Lines[0].Contains("exclue"), "une suite qui dépend du parcours de départ d’une autre classe est écartée");
var joinLancer = conjurerGuide.Run(new(1, "quete", "65716")).Lines;
Check(!joinLancer[0].Contains("exclue") && !joinLancer.Any(line => line.Contains("job actuel incompatible")),
    "un élémentaliste peut rejoindre la guilde des maîtres d’hast sans être déjà maître d’hast : " + string.Join(" | ", joinLancer));
Check(!conjurerGuide.Run(new(1, "quete", "65754")).Lines[0].Contains("exclue"), "le parcours « rejoindre plus tard » d’une autre classe reste ouvert");
var conjurerBlue = conjurerGuide.Run(new(1, "zone", "toutes", "bleue"));
Check(conjurerBlue.Lines.Any(line => line.StartsWith("Quêtes bleues faites · ")) && conjurerBlue.Lines.Contains("Par extension")
    && conjurerBlue.Lines.Any(line => line.StartsWith("A Realm Reborn — ")) && conjurerBlue.Lines.Any(line => line.StartsWith("Dawntrail — ")),
    "le bilan bleu donne le pourcentage global et le détail par extension");
var perExpansion = conjurerBlue.Lines.SkipWhile(line => line != "Par extension").Skip(1).TakeWhile(line => line != "Détail par zone")
    .Select(line => Regex.Match(line, @"— (\d+)/(\d+) faites")).Where(match => match.Success).ToArray();
var globalBlue = Regex.Match(conjurerBlue.Lines.Single(line => line.StartsWith("Progression — ")), @"(\d+)/(\d+) terminées");
Check(perExpansion.Sum(match => int.Parse(match.Groups[2].Value)) == int.Parse(globalBlue.Groups[2].Value)
    && perExpansion.Sum(match => int.Parse(match.Groups[1].Value)) == int.Parse(globalBlue.Groups[1].Value),
    "la somme des extensions retombe sur le total global");
Check(!conjurerGuide.Run(new(1, "zone", "Vieille Gridania", "bleue")).Lines.Any(line => line.Contains("[#65718]")),
    "le parcours « rejoindre plus tard » de la classe de départ n’est pas une bleue restante");

var mapDisplay = new RecordingMap();
var mapGuide = new GuideFFXIVTerminal.Guide(catalog, conjurer, null, mapDisplay);
var oreMap = mapGuide.Run(new(1, "carte", "Minerai de cuivre", Cible: "objet"));
Check(oreMap.Ok && mapDisplay.Pins.Count > 0 && mapDisplay.Pins.All(pin => pin.Icon != MapIcons.Flag),
    "carte objet pose des marqueurs avec l’icône de récolte : " + string.Join(" | ", oreMap.Lines));
Check(oreMap.Lines.Concat(mapDisplay.Pins.Select(pin => pin.Label)).Any(line => line.Contains("Thanalan") && line.Contains("X 2") || line.Contains("X 19.2")),
    "le point de récolte du minerai de cuivre est au Thanalan avec des coordonnées");
var fishMap = mapGuide.Run(new(1, "carte", "Gobie de Merlthor", Cible: "objet"));
Check(fishMap.Ok && mapDisplay.Pins.All(pin => pin.Icon == MapIcons.Fishing && pin.TerritoryId == 137)
    && fishMap.Lines.Any(line => Regex.Match(line, @"Limsa Lominsa - L'Entrepont \(X (\d+)\.\d · Y (\d+)") is { Success: true } at && int.Parse(at.Groups[1].Value) is > 5 and < 11),
    "la carte privilégie la zone actuelle et convertit les coordonnées de pêche : " + string.Join(" | ", fishMap.Lines));
var steppePins = new GuideFFXIVTerminal.Guide(catalog, character, null, mapDisplay).Run(new(1, "carte", "Steppe d'Azim", Cible: "vents"));
Check(steppePins.Ok && mapDisplay.Pins.Count(pin => pin.Icon == MapIcons.AetherCurrent) == 2
    && mapDisplay.Pins.Any(pin => pin.Label.Contains("X 23.6") && pin.Label.Contains("Y 20.5")),
    "carte vents marque les deux vents manquants de la steppe : " + string.Join(" | ", steppePins.Lines));
Check(mapGuide.Run(new(1, "carte", "", Cible: "efface")).Ok && mapDisplay.Cleared, "carte efface retire le marqueur");

var hunter = new TestCharacter { Bills = [new HuntBill(0, 3, [1, 0, 3, 0, 0])] };
var hunt = new GuideFFXIVTerminal.Guide(catalog, hunter).Run(new(1, "chasse", ""));
Check(hunt.Ok && hunt.Lines.Any(line => line.Contains("1/3")) && hunt.Lines.Any(line => line.Contains("terminée"))
    && hunt.Lines.Any(line => line.Contains("ALÉA")), "chasse lit les billets, les compteurs et les cibles d’ALÉA : " + string.Join(" | ", hunt.Lines));

using (var prices = System.Text.Json.JsonDocument.Parse("""
    {"results":[{"itemId":5106,"nq":{"minListing":{"world":{"price":12},"dc":{"price":8,"worldId":40}},"medianListing":{"world":{"price":13}},
    "recentPurchase":{"world":{"price":11,"timestamp":1}},"averageSalePrice":{"world":{"price":10},"dc":{"price":9}},
    "dailySaleVelocity":{"world":{"quantity":40},"dc":{"quantity":200}}},"hq":{"minListing":{}},"worldUploadTimes":[{"worldId":33,"timestamp":1795780000000}]}],"failedItems":[3]}
    """))
{
    var parsed = UniversalisMarket.Parse(prices);
    Check(parsed.TryGetValue((5106, false), out var copper) && copper.WorldListing == 12 && copper.DcListing == 8 && copper.WorldVelocity == 40
        && copper.SellPrice is > 11 and < 12 && copper.Updated is not null && !parsed.ContainsKey((5106, true)),
        "le format agrégé d’Universalis est lu champ par champ");
}
var trader = new TestCharacter { HomeWorld = 33, Holdings = [new InventoryStack(5106, 99, false, "sacs"), new InventoryStack(5530, 1, false, "sacs")] };
var sale = new GuideFFXIVTerminal.Guide(catalog, trader, new FixedMarket(new() { [(5106u, false)] = new(5106, false, 300, 280, 300, 10, 250, 260, 40, null),
    [(5530u, false)] = new(5530, false, 80000, 60000, null, 0.1, null, null, 0, null) })).Run(new(1, "vente", "", Minimum: 2000));
Check(sale.Ok && sale.Lines.Any(line => line.StartsWith("À mettre en vente (1)")) && sale.Lines.Any(line => line.Contains("Minerai de cuivre") && line.Contains("×99"))
    && sale.Lines.Any(line => line.StartsWith("Rentables mais lents")), "vente classe les objets rentables et les ventes lentes : " + string.Join(" | ", sale.Lines));
// The starting class read from the game may be empty: completed introduction quests decide instead.
var archerStart = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter { CurrentJobLevel = 86, CompletedQuests = new HashSet<uint> { 65575, 65659 } });
Check(archerStart.Run(new(1, "quete", "65717")).Lines[0].Contains("exclue (autre départ") && archerStart.Run(new(1, "quete", "65643")).Lines[0].Contains("exclue (autre départ"),
    "la classe et la cité de départ se déduisent des quêtes d’ouverture terminées");
// Two job conditions where the second has no level: only the first one counts.
Check(!archerStart.Run(new(1, "quete", "66249")).Lines.Any(line => line.Contains("plusieurs conditions")), "une 2e condition de job sans niveau est ignorée");
// Another owned job qualifies: the quest is accessible after a job change.
var switcher = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter { CurrentJobLevel = 86, Levels = new() { [37] = 70 },
    CompletedQuests = new HashSet<uint>(catalog.Graph.Quests[68798].Previous) }).Run(new(1, "quete", "68798"));
Check(switcher.Lines[0].EndsWith("accessible en changeant de job") && switcher.Lines.Any(line => line.Contains("Job : passe en")),
    "une quête d’un autre job possédé est accessible en changeant de job : " + string.Join(" | ", switcher.Lines));
// Veteran profile: lancer start in Gridania (read only from the city opening), archer and conjurer
// joined later, Dragoon and White Mage owned. Generic rules, no per-character list.
var veteran = new TestCharacter
{
    CurrentJobId = 39, CurrentJobLevel = 80,
    Levels = new() { [5] = 50, [23] = 50, [4] = 90, [22] = 90, [6] = 100, [24] = 100, [39] = 80 },
    CompletedQuests = new HashSet<uint> { 65575, 65621, 65559, 65717, 65667, 65755, 65582, 65718 },
};
var veteranGuide = new GuideFFXIVTerminal.Guide(catalog, veteran);
string First(string id) => veteranGuide.Run(new(1, "quete", id)).Lines[0];
Check(First("65557").Contains("exclue (autre départ"), "La voie de l'archerie (parcours de départ archer) ne concerne pas un départ maître d'hast : " + First("65557"));
Check(First("65558").Contains("exclue (autre départ"), "La voie de l'élémentalisme (parcours de départ) ne concerne pas ce personnage : " + First("65558"));
Check(First("65716").Contains("exclue (autre départ"), "Premiers pas maîtres d'hast ne concerne pas un personnage qui a commencé maître d'hast : " + First("65716"));
Check(First("65668").Contains("exclue"), "la suite du parcours « rejoindre plus tard » de la classe de départ est écartée : " + First("65668"));
Check(First("65603").Contains("exclue"), "le niv. 10 du parcours de départ archer est écarté pour un archer rejoint plus tard : " + First("65603"));
Check(!First("65670").Contains("exclue"), "le niv. 10 du parcours « rejoindre plus tard » de l'archer reste à faire : " + First("65670"));
var lancerTen = veteranGuide.Run(new(1, "quete", "65571")).Lines;
Check(!lancerTen[0].Contains("exclue") && lancerTen.Any(line => line.Contains("[#65583]")),
    "le niv. 10 du maître d'hast attend la quête niv. 5 : " + string.Join(" | ", lancerTen));
Check(!First("65583").Contains("exclue") && !First("65583").Contains("bloquée"), "posséder la classe ne marque pas ses quêtes comme faites : " + First("65583"));
Check(!First("65591").Contains("exclue"), "une vraie quête de progression de maître d'hast reste à faire : " + First("65591"));
Check(First("67645").Contains("accessible") || First("67645").Contains("bloquée"), "le déblocage d'une classe non possédée reste proposé : " + First("67645"));
// A class owned without its "join later" quest in the log: that variant is obsolete but counts as done.
var ownedArcher = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter
{
    CurrentJobId = 39, CurrentJobLevel = 80, Levels = veteran.Levels, CompletedQuests = new HashSet<uint> { 65575, 65621, 65559 },
});
Check(ownedArcher.Run(new(1, "quete", "65717")).Lines[0].Contains("exclue (classe ou job déjà débloqué)"), "Premiers pas archers est sans objet quand l'archer est déjà débloqué");
var archerNext = ownedArcher.Run(new(1, "quete", "65667")).Lines;
Check(!archerNext[0].Contains("exclue") && !archerNext.Any(line => line.Contains("[#65717]")),
    "la quête suivante ne redemande pas la variante sans objet : " + string.Join(" | ", archerNext));
var archerSeries = veteranGuide.Run(new(1, "suite", "Quêtes d'archer"));
Check(archerSeries.Lines.Any(line => line.StartsWith("Variantes écartées")) && !archerSeries.Lines.Any(line => line.Contains("[#65557]") && line.StartsWith("  - ")),
    "la suite de l'archer retire les variantes sans objet : " + string.Join(" | ", archerSeries.Lines.Take(8)));
var palace = new GuideFFXIVTerminal.Guide(catalog, veteran).Run(new(1, "objectif", "Palais des morts"));
Check(palace.Ok && palace.Lines[0].Contains("étapes débloquées") && palace.Lines.Count(line => line.StartsWith("  - le Palais des morts")) >= 20,
    "le Palais des morts affiche chaque palier : " + string.Join(" | ", palace.Lines.Take(4)));
var relic = new GuideFFXIVTerminal.Guide(catalog, veteran).Run(new(1, "quete", "66655"));
Check(relic.Lines.Any(line => line.Contains("Objets demandés") && line.Contains("Bardiche de barbare") && line.Contains("possédé 0")),
    "la restauration de relique indique l’arme à apporter et ce qui est possédé : " + string.Join(" | ", relic.Lines));
var gcQuest = catalog.Sheet<Quest>().First(row => row.GrandCompany.RowId == 1 && row.RowId >= 65_536 && row.Name.ExtractText().Length > 0
    && row.PreviousQuest.All(previous => previous.RowId == 0));
var noCompany = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter { CurrentJobLevel = 90, Company = 2 }).Run(new(1, "quete", gcQuest.RowId.ToString()));
Check(noCompany.Lines.Any(line => line.Contains("réservée aux membres")), "une quête de Grande Compagnie vérifie la compagnie : " + string.Join(" | ", noCompany.Lines));
var oldAccount = new GuideFFXIVTerminal.Guide(catalog, new TestCharacter { CurrentJobLevel = 100, Expansion = 0 }).Run(new(1, "quete", "68052"));
Check(oldAccount.Lines.Any(line => line.Contains("non possédée")), "une quête d’une extension non possédée est bloquée");
var eliteHunter = new TestCharacter { Bills = [new HuntBill(4, 53, [0, 0, 0, 0, 0])] };
var eliteMap = new RecordingMap();
var elite = new GuideFFXIVTerminal.Guide(catalog, eliteHunter, null, eliteMap).Run(new(1, "carte", "", Cible: "chasse"));
Check(elite.Ok && eliteMap.Pins.Count >= 3 && eliteMap.Pins.All(pin => pin.Icon == MapIcons.EliteHunt),
    "une cible d’élite affiche plusieurs points d’apparition possibles : " + string.Join(" | ", elite.Lines));
var huntMap = new RecordingMap();
var huntWithMap = new GuideFFXIVTerminal.Guide(catalog, eliteHunter, null, huntMap).Run(new(1, "chasse", ""));
Check(huntWithMap.Ok && huntMap.Pins.Count >= 3 && huntWithMap.Lines.Any(line => line.StartsWith("Carte du jeu ouverte")),
    "chasse ouvre aussi la carte du jeu sur les cibles : " + string.Join(" | ", huntWithMap.Lines));
var troll = new GuideFFXIVTerminal.Guide(catalog, trader, new FixedMarket(new() { [(5106u, false)] = new(5106, false, 20_000_000, null, null, 0, null, null, 0, null) }))
    .Run(new(1, "vente", "", Minimum: 2000));
Check(troll.Lines.Any(line => line.StartsWith("À mettre en vente (0)")) && troll.Lines.Any(line => line.StartsWith("Prix douteux")),
    "une annonce sans aucune vente n’est pas comptée comme un gain : " + string.Join(" | ", troll.Lines));
var taxed = new GuideFFXIVTerminal.Guide(catalog, trader, new FixedMarket(new() { [(5106u, false)] = new(5106, false, 300, 280, 300, 10, 250, 260, 40, null) }, (0.03, "Kugane")))
    .Run(new(1, "vente", "", Minimum: 2000));
Check(taxed.Lines[0].Contains("taxe de 3 %") && taxed.Lines[0].Contains("Kugane") && taxed.Lines.Any(line => line.Contains($"≈ {Gil.Format(99 * 300 * 0.97)} net")),
    "la taxe la plus basse de la semaine est appliquée : " + string.Join(" | ", taxed.Lines));
Console.WriteLine("Version 0.7 : départ, extensions, carte, chasse et marché vérifiés.");

character.IsReady = false;
Check(!guide.Run(new(1, "journal", "")).Ok, "la progression exige un personnage connecté");
character.IsReady = true;
var legacyProfile = guide.Run(new(1, "perso", ""));
var identityProfile = guide.Run(new(1, "perso", "", Options: new Dictionary<string, string> { ["identite"] = "true" }));
Check(legacyProfile.Data is null, "perso sans option conserve une réponse JSON sans data");
Check(identityProfile.Lines.SequenceEqual(legacyProfile.Lines), "perso --identite conserve exactement les lignes historiques");
var identityJson = System.Text.Json.JsonSerializer.Serialize(identityProfile.Data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
using var identityDocument = System.Text.Json.JsonDocument.Parse(identityJson);
var identityFields = identityDocument.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray();
Check(identityFields.SequenceEqual(new[] { "job", "niveau", "personnage", "quetesEnCours", "quetesTerminees", "zone" }.Order()) &&
      identityJson.Contains("\"personnage\":\"Saya Test\"") && identityJson.Contains("\"niveau\":38"),
    "perso --identite fournit seulement les champs utiles au cockpit : " + identityJson);

// --- 0.8: activity tracker ---
{
    var friday = new DateTimeOffset(2026, 11, 27, 14, 0, 0, TimeSpan.Zero); // Friday, before the daily reset
    var paris0 = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
    var pastText = ResetClock.Format(friday.AddDays(-1), friday, paris0);
    Check(pastText.Contains("il y a 1 j") && !pastText.Contains("maintenant"), "une date passée de 1 jour affiche « il y a » : " + pastText);
    Check(ResetClock.Format(friday.AddSeconds(-20), friday, paris0).Contains("maintenant"), "un écart de quelques secondes reste « maintenant »");
    var daily = ResetClock.Period(ResetKind.Daily, friday)!.Value;
    Check(daily.Start == new DateTimeOffset(2026, 11, 26, 15, 0, 0, TimeSpan.Zero) && daily.End == new DateTimeOffset(2026, 11, 27, 15, 0, 0, TimeSpan.Zero),
        "la remise à zéro quotidienne est à 15:00 UTC");
    var weekly = ResetClock.Period(ResetKind.Weekly, friday)!.Value;
    Check(weekly.Start.DayOfWeek == DayOfWeek.Tuesday && weekly.Start.Hour == 8 && weekly.End == new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
        "la remise à zéro hebdomadaire est le mardi à 08:00 UTC");
    Check(ResetClock.Period(ResetKind.Weekly, weekly.End)!.Value.Start == weekly.End, "une remise à zéro pile sur l’heure ouvre la nouvelle période");
    Check(ResetClock.Period(ResetKind.FashionReport, friday)!.Value.IsOpen && !ResetClock.Period(ResetKind.FashionReport, friday.AddDays(-2))!.Value.IsOpen,
        "la revue de mode ouvre le vendredi");
    Check(ResetClock.Period(ResetKind.JumboCactpot, friday, 3)!.Value.End == new DateTimeOffset(2026, 11, 28, 19, 0, 0, TimeSpan.Zero),
        "le tirage du Jumbo Cactpot européen est le samedi à 19:00 UTC");
    // Daylight saving time: the reset stays at 08:00 UTC but moves from 09:00 to 10:00 in Paris.
    var paris = TimeZoneInfo.CreateCustomTimeZone("Test/Paris", TimeSpan.FromHours(1), "Paris", "CET", "CEST",
    [
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday)),
    ]);
    var beforeDst = ResetClock.Period(ResetKind.Weekly, new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero))!.Value.End;
    var afterDst = ResetClock.Period(ResetKind.Weekly, new DateTimeOffset(2026, 3, 30, 0, 0, 0, TimeSpan.Zero))!.Value.End;
    Check(ResetClock.Local(beforeDst, paris).EndsWith("09:00") && ResetClock.Local(afterDst, paris).EndsWith("10:00")
        && ResetClock.OffsetLabel(afterDst, paris) == "UTC+2",
        $"l’heure locale suit le changement d’heure : {ResetClock.Local(beforeDst, paris)} puis {ResetClock.Local(afterDst, paris)}");

    var snapshot = new ActivitySnapshot
    {
        CharacterKey = "test", Region = 3,
        Roulettes = new Dictionary<uint, bool> { [1] = true, [2] = false, [3] = false },
        TribeAllowances = 4, CustomDeliveryAllowances = 0, LeveAllowances = 95,
        HasWondrousTails = true, WondrousTailsStickers = 5, WondrousTailsSecondChances = 2, WondrousTailsExpires = weekly.End,
        NextMapAllowance = friday.AddHours(3), MapTimerRead = true, IsMentor = false,
        Retainers = [new RetainerState(90, 10, friday.AddHours(-1), 3, friday.AddDays(2)), new RetainerState(90, 10, friday.AddHours(5), 0, null)],
        Currencies = new Dictionary<uint, int> { [1] = 1_234_567, [20] = 89_000, [26807] = 1200 },
        GrandCompanySealCap = 90_000, WeeklyTomestones = 450, WeeklyTomestoneLimit = 450, LimitedTomestoneItem = ActivityCatalog.LimitedTomestone(catalog),
    };
    // Gold Saucer, Fashion Report, Triple Triad and the first custom delivery client are unlocked.
    var unlockedFeatures = new HashSet<uint> { 65971, 68617, 65973, 67087 };
    var player = new TestCharacter { Levels = new() { [24] = 100, [16] = 50 }, Expansion = 5, Company = 2, Snapshot = snapshot, CompletedQuests = unlockedFeatures };
    var activityLog = new MemoryActivityLog();
    var clockNow = friday;
    GuideReply Ask(string mode, string query = "", string? cible = null) =>
        new GuideFFXIVTerminal.Guide(catalog, player, null, null, activityLog, () => clockNow).Run(new(1, mode, query, Cible: cible, Fuseau: "UTC"));
    var day = Ask("quotidien");
    string Row(GuideReply reply, string name) => reply.Lines.FirstOrDefault(line => line.Contains(name)) ?? "(absent)";
    Check(Row(day, "gain de niveaux").Contains("[fait]") && Row(day, "gain de niveaux").Contains("détecté")
        && Row(day, "donjons avancés").Contains("[à faire]"), "les missions aléatoires sont lues en jeu : " + Row(day, "gain de niveaux"));
    Check(Row(day, "peuples alliés").Contains("4 quête(s)"), "les quêtes de peuples alliés restantes sont lues");
    Check(Row(day, "Mini Cactpot").Contains("[à vérifier]") && Row(day, "Mini Cactpot").Contains("non lisible") && Row(day, "Mini Cactpot").Contains("+1"),
        "une activité non lisible n’est jamais annoncée faite sans preuve : " + Row(day, "Mini Cactpot"));
    Check(Row(day, "Servants").Contains("[à faire]") && Row(day, "Servants").Contains("1 tâche(s) terminée(s)"), "les servants revenus sont signalés");
    Check(Row(day, "Carte au trésor à récolter").Contains("[en attente]"), "le minuteur de carte au trésor récoltée est lu : " + Row(day, "Carte au trésor"));
    Check(day.Data is ActivityView[] views && views.Any(view => view.Cle == "mini-cactpot" && view.Fiabilite == "non lisible"), "quotidien renvoie aussi des données structurées");

    var marked = Ask("activite", "mini-cactpot", "fait");
    Check(marked.Ok && marked.Lines[0].StartsWith("Noté") && Row(Ask("quotidien"), "Mini Cactpot").Contains("confirmé à la main"),
        "une note manuelle compte pour la période en cours : " + string.Join(" | ", marked.Lines));
    clockNow = friday.AddHours(2); // after the daily reset
    Check(Row(Ask("quotidien"), "Mini Cactpot").Contains("[à vérifier]"), "la note manuelle expire à la remise à zéro");
    Ask("activite", "tribus", "fait");
    Check(Row(Ask("quotidien"), "peuples alliés").Contains("noté à la main, mais"), "le jeu l’emporte sur une note contraire");

    var week = Ask("hebdo");
    Check(Row(week, "Khloé").Contains("5/9 vignettes") && Row(week, "Livraisons").Contains("[fait]") && Row(week, "Mémoquartz").Contains("[fait]"),
        "le carnet de Khloé, les livraisons et le plafond de mémoquartz sont lus : " + Row(week, "Khloé"));
    clockNow = friday.AddDays(-2); // Wednesday
    Check(Row(Ask("hebdo"), "Revue de mode").Contains("[en attente]") && Row(Ask("hebdo"), "Revue de mode").Contains("ouvre"), "la revue de mode est fermée en début de semaine");
    clockNow = friday;

    var priorities = Ask("priorites");
    Check(priorities.Ok && priorities.Lines.Count > 2 && !priorities.Lines.Any(line => line.Contains("Livraisons spéciales")),
        "les priorités écartent ce qui est déjà fait : " + string.Join(" | ", priorities.Lines.Take(4)));
    var resets = Ask("reset");
    Check(resets.Ok && resets.Lines.Any(line => line.Contains("Jumbo Cactpot")) && resets.Lines.Any(line => line.Contains("carte au trésor")),
        "reset liste les remises à zéro et les minuteurs : " + string.Join(" | ", resets.Lines));
    var money = Ask("monnaies");
    Check(money.Lines.Any(line => line.Contains("89") && line.Contains("presque au plafond")), "les monnaies proches du plafond sont signalées : " + string.Join(" | ", money.Lines));
    Check(Ask("gils").Lines[0].Contains("1"), "gils affiche le portefeuille");
    Check(Ask("farm").Ok && Ask("endgame").Ok, "farm et endgame répondent");
    Check(!Ask("activite", "inexistante").Ok, "une activité inconnue est signalée");
    Check(!new GuideFFXIVTerminal.Guide(catalog, new TestCharacter()).Run(new(1, "quotidien", "")).Ok, "sans lecture des activités, le suivi le dit");

    // 0.9 — unlocks, eligibility, counters, objectives, economy.
    Check(catalog.Sheet<Item>().GetRow(ActivityCatalog.LimitedTomestone(catalog)).Name.ExtractText().Contains("mnémonique"),
        "le mémoquartz plafonné est celui dont la limite hebdomadaire est définie (mnémonique)");
    Check(Row(Ask("hebdo"), "Mémoquartz").Contains("mnémonique"), "le nom du mémoquartz plafonné est le même partout");
    Check(Row(day, "mentor").Contains("[pas encore disponible]") && Row(day, "mentor").Contains("mentor"), "la roulette mentor exige le statut de mentor : " + Row(day, "mentor"));
    var expertDuties = catalog.Sheet<ContentFinderCondition>().Where(duty => duty.ExpertRoulette && !duty.Name.IsEmpty).ToArray();
    var partly = new TestCharacter
    {
        Levels = new() { [24] = 100 }, Expansion = 5, Company = 2, CompletedQuests = unlockedFeatures,
        Snapshot = snapshot with { Roulettes = new Dictionary<uint, bool> { [5] = false },
            Duties = expertDuties.Select((duty, index) => new DutyState(duty.RowId, index == 0, false)).ToDictionary(state => state.DutyId) },
    };
    var expert = new GuideFFXIVTerminal.Guide(catalog, partly, null, null, activityLog, () => clockNow).Run(new(1, "quotidien", "", Fuseau: "UTC"));
    Check(expertDuties.Length < 2 || (Row(expert, "expert").Contains("[pas encore disponible]") && Row(expert, "expert").Contains("manque")),
        "la roulette expert demande toutes ses missions débloquées : " + Row(expert, "expert"));
    Check(!Ask("activite", "role-recherche", "fait").Ok && Row(Ask("farm"), "Rôle recherché").Contains("[répétable]"), "le rôle recherché est répétable sans limite quotidienne");
    var noGatherer = new TestCharacter { Levels = new() { [24] = 100, [16] = 16 }, Expansion = 5, Company = 2, Snapshot = snapshot, CompletedQuests = unlockedFeatures };
    Check(Row(new GuideFFXIVTerminal.Guide(catalog, noGatherer, null, null, activityLog, () => clockNow).Run(new(1, "quotidien", "", Fuseau: "UTC")), "Carte au trésor à récolter")
        .Contains("[pas encore disponible]"), "le délai de 18 h ne concerne que la récolte (récolteur niveau 40)");
    var freeMap = new TestCharacter { Levels = new() { [24] = 100, [16] = 50 }, Expansion = 5, Company = 2, CompletedQuests = unlockedFeatures, Snapshot = snapshot with { NextMapAllowance = null } };
    Check(Row(new GuideFFXIVTerminal.Guide(catalog, freeMap, null, null, activityLog, () => clockNow).Run(new(1, "quotidien", "", Fuseau: "UTC")), "Carte au trésor à récolter")
        .Contains("[à faire]"), "sans délai en cours, une carte peut être récoltée");
    var expiredJournal = new TestCharacter { Levels = new() { [24] = 100 }, Expansion = 5, Company = 2, CompletedQuests = unlockedFeatures,
        Snapshot = snapshot with { WondrousTailsExpires = friday.AddDays(-3) } };
    var khloe = new GuideFFXIVTerminal.Guide(catalog, expiredJournal, null, null, activityLog, () => clockNow).Run(new(1, "activite", "carnet-khloe", Fuseau: "UTC"));
    Check(khloe.Lines.Any(line => line.Contains("carnet expiré")) && khloe.Lines.Any(line => line.StartsWith("  Récompense : nouveau carnet")),
        "l’expiration du carnet et le renouvellement du mardi sont séparés : " + string.Join(" | ", khloe.Lines));
    var noClient = new TestCharacter { Levels = new() { [24] = 100 }, Expansion = 5, Company = 2, Snapshot = snapshot with { CustomDeliveryAllowances = 12 } };
    var noClientGuide = new GuideFFXIVTerminal.Guide(catalog, noClient, null, null, activityLog, () => clockNow);
    Check(Row(noClientGuide.Run(new(1, "hebdo", "", Fuseau: "UTC")), "Livraisons").Contains("[pas encore disponible]")
        && !noClientGuide.Run(new(1, "priorites", "", Fuseau: "UTC")).Lines.Any(line => line.Contains("Livraisons")),
        "sans client débloqué, les livraisons ne sont jamais proposées : " + Row(noClientGuide.Run(new(1, "hebdo", "", Fuseau: "UTC")), "Livraisons"));
    var allPriorities = Ask("priorites");
    Check(allPriorities.Data is ActivityView[] ranked && ranked.All(view => view.Etat != "pas encore disponible"), "une activité verrouillée n’est jamais une priorité");
    var pgs = new GuideFFXIVTerminal.Guide(catalog, player, null, null, activityLog, () => clockNow)
        .Run(new(1, "priorites", "", Fuseau: "UTC", Objectif: "pgs"));
    Check(pgs.Ok && pgs.Data is ActivityView[] pgsViews && pgsViews.Length > 0 && pgsViews.All(view => view.Objectifs!.Contains("pgs")),
        "les priorités suivent l’objectif choisi : " + string.Join(" | ", pgs.Lines.Take(4)));
    Ask("activite", "jumbo-cactpot", "+1");
    Ask("activite", "jumbo-cactpot", "+1");
    Check(Row(Ask("hebdo"), "Jumbo Cactpot").Contains("2/3"), "les tentatives sont comptées une à une : " + Row(Ask("hebdo"), "Jumbo Cactpot"));
    var allCurrencies = Ask("monnaies", "toutes");
    Check(allCurrencies.Lines.Any(line => line.StartsWith("À zéro :") && line.Contains("Marque de loup")), "les monnaies à zéro sont listées sur demande");

    // Economy: the best exchange for bicolor gems, priced by a fixed market.
    var gemDeal = new ExchangeIndex(catalog).ByCurrency[26807].First(exchange => TradeGuide.IsTradable(catalog.Sheet<Item>().GetRow(exchange.ItemId)));
    var trader09 = new TestCharacter { Levels = new() { [24] = 100 }, Expansion = 5, Company = 2, HomeWorld = 400, CompletedQuests = unlockedFeatures, Snapshot = snapshot };
    var gemMarket = new FixedMarket(new() { [(gemDeal.ItemId, false)] = new(gemDeal.ItemId, false, 5000, 4800, 4900, 12, null, null, 30, friday.AddHours(-2)) }, (0.03, "Kugane"));
    var economy = new GuideFFXIVTerminal.Guide(catalog, trader09, gemMarket, null, activityLog, () => clockNow).Run(new(1, "economie", "", Fuseau: "UTC", Objectif: "5000000"));
    Check(economy.Ok && economy.Lines.Any(line => line.Contains("Gemme bicolore") && line.Contains("par unité de monnaie"))
        && economy.Lines.Any(line => line.Contains("Gils par heure")) && economy.Lines.Any(line => line.StartsWith("Objectif 5")) && economy.Data is not null,
        "economie convertit les monnaies, estime les gils par heure et suit l’objectif : " + string.Join(" | ", economy.Lines.Take(8)));
    var contents = Ask("contenus");
    Check(contents.Ok, "contenus répond : " + string.Join(" | ", contents.Lines.Take(3)));
    if (Environment.GetEnvironmentVariable("SHOW_ACTIVITIES") is not null)
        foreach (var mode in new[] { "quotidien", "hebdo", "priorites", "reset", "monnaies", "gils", "farm", "endgame", "contenus" })
            Console.WriteLine($"=== {mode}{Environment.NewLine}{string.Join(Environment.NewLine, Ask(mode).Lines)}");
    Console.WriteLine("Suivi des activités : remises à zéro, détection, notes manuelles et priorités vérifiés.");
}
// Module tests: every static class named *ModuleTests with a Run(GameCatalog) method (tests/offline/Modules/).
foreach (var tests in typeof(TestCharacter).Assembly.GetTypes().Where(type => type.Name.EndsWith("ModuleTests", StringComparison.Ordinal)).OrderBy(type => type.Name))
    tests.GetMethod("Run", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [catalog]);
// Journal objective of the CURRENT sequence (it once showed the next one): "Le mal rongeur d'âme" (70825),
// sequence 3 = talk to Yaana in Solution Neuf (X 7.8 Y 20.2), not back at the Trois Queues.
var arcadion = catalog.Sheet<Quest>().GetRow(70825);
var atThree = catalog.ActiveObjectives(arcadion, 3).ToArray();
Check(atThree.Length == 1 && atThree[0].Contains("Solution Neuf") && atThree[0].Contains("Y 20.2"),
    "objectif du journal de la séquence en cours : " + string.Join(" | ", atThree));
// Object named by a macro in the objective: quest 66740 ("Obtenir un morceau de papier décomposé en participant à l'ALÉA…").
var paper = string.Join(" | ", catalog.ActiveObjectives(catalog.Sheet<Quest>().GetRow(66740), 2));
Check(paper.StartsWith("Obtenir un morceau de papier décomposé en participant", StringComparison.Ordinal) && !paper.Contains("  "),
    "objectif de quête avec objet résolu : " + paper);
var atOne = catalog.ActiveObjectives(arcadion, 1).ToArray();
Check(atOne.Length == 1 && atOne[0].Contains("Trois Queues"), "objectif de la séquence 1 : " + string.Join(" | ", atOne));
// Languages of the Party Finder: answers AND game names follow the request; French again afterwards.
foreach (var (language, zone, expected) in new[]
{
    ("en", "Azim Steppe", "field aether currents 2/4 attuned"),
    ("de", "Azim-Steppe", "Feld-Ätherströme 2/4 gefunden"),
    ("ja", "アジムステップ", "フィールドの風脈 2/4 交信済み"),
    ("fr", "Steppe d'Azim", "vents du terrain 2/4 obtenus"),
})
{
    var translated = guide.Run(new GuideRequest(1, "vol", zone, Langue: language));
    Check(translated.Ok && translated.Lines.Any(line => line.Contains(expected)),
        $"vol en {language} : « {expected} » attendu : " + string.Join(" | ", translated.Lines.Take(3)));
}
var unknownEnglish = guide.Run(new GuideRequest(1, "vol", "zzzz", Langue: "en"));
Check(!unknownEnglish.Ok && unknownEnglish.Lines.Any(line => line.Contains("No flight zone found")), "erreur traduite en anglais : " + string.Join(" | ", unknownEnglish.Lines));
Loc.Lang = "fr";

Console.WriteLine("Données FFXIV FR : vérifications réussies.");

static void Check(bool passed, string name)
{
    if (!passed) throw new Exception(name);
}

// Scope of the progress totals: unique, non-festival quests that are still possible for this
// character (choices already made, other starts and obsolete unlock variants are left out).
static bool InProgressScope(Quest row, ICharacter character, GuideFFXIVTerminal.QuestAvailability scope) =>
    !row.IsRepeatable && row.DailyQuestPool == 0 && row.Festival.RowId == 0 &&
    (character.Completed(row.RowId) || !scope.IsUnreachable(row.RowId));

static void CheckPercentages(GuideReply reply, int done, int total)
{
    var french = CultureInfo.GetCultureInfo("fr-FR");
    string Percent(int count, int denominator) => (100d * count / denominator).ToString("0.#", french);
    Check(reply.Lines.Contains($"Progression — {done}/{total} terminées ({Percent(done, total)} %)."),
        "le taux terminé se calcule sur le total");
    var remaining = total - done;
    var line = reply.Lines.Single(line => line.StartsWith($"Parmi les {remaining} restantes"));
    var parts = Regex.Matches(line, @"(\d+) \(([\d,]+) %\)");
    Check(parts.Count == 4 && parts.Sum(part => int.Parse(part.Groups[1].Value, french)) == remaining
        && parts.All(part => part.Groups[2].Value == Percent(int.Parse(part.Groups[1].Value, french), remaining)),
        "les quatre états sont disjoints et les parts se calculent sur le reste");
}

static void CheckBlockedSplit(GuideReply reply, bool onlyBlue)
{
    var line = reply.Lines.Single(line => line.StartsWith("Parmi les "));
    var split = Regex.Match(line, @"(\d+) \([\d,]+ %\) bloquées \((\d+) bleues, (\d+) non bleues\)");
    Check(split.Success, "le bilan indique combien de quêtes bloquées sont bleues ou non bleues");
    var blocked = int.Parse(split.Groups[1].Value);
    var blue = int.Parse(split.Groups[2].Value);
    var other = int.Parse(split.Groups[3].Value);
    Check(blue > 0 && blocked == blue + other && (onlyBlue ? other == 0 : other > 0),
        "chaque quête bloquée figure dans la bonne catégorie du total");
}


sealed class RecordingMap : IMapDisplay
{
    public List<MapPin> Pins { get; private set; } = [];
    public bool Cleared { get; private set; }
    public string? Show(IReadOnlyList<MapPin> pins, string title) { Pins = pins.ToList(); Cleared = false; return null; }
    public string? Clear() { Pins = []; Cleared = true; return null; }
}

sealed class FixedMarket(Dictionary<(uint, bool), MarketPrice> prices, (double, string?)? tax = null) : IMarket
{
    public (double Rate, string? City) TaxRate(uint worldId) => tax ?? (IMarket.DefaultTax, null);
    public IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> Prices(IReadOnlyCollection<uint> itemIds, uint worldId) =>
        prices.Where(entry => itemIds.Contains(entry.Key.Item1)).ToDictionary(entry => entry.Key, entry => entry.Value);
}

sealed class TestCharacter : ICharacter
{
    public string CharacterName { get; init; } = "Saya Test";
    public uint FirstClass { get; init; }
    public Dictionary<uint, int>? Levels { get; init; }
    public IReadOnlyDictionary<uint, int> JobLevels => Levels ?? new Dictionary<uint, int>();
    public uint? Company { get; init; }
    public int Expansion { get; init; } = -1;
    public uint? GrandCompanyId => Company;
    public int MaxExpansion => Expansion;
    public int CompanyRank { get; init; } = 1;
    public int? GrandCompanyRank(uint company) => Company is null ? null : CompanyRank;
    public uint StartTown { get; init; }
    public uint HomeWorld { get; init; }
    public List<InventoryStack> Holdings { get; init; } = [];
    public List<HuntBill> Bills { get; init; } = [];
    public uint FirstClassId => FirstClass;
    public uint StartTownId => StartTown;
    public uint HomeWorldId => HomeWorld;
    public IReadOnlyList<InventoryStack> Stacks => Holdings;
    public IReadOnlyList<HuntBill> HuntBills => Bills;
    public bool IsReady { get; set; } = true;
    public uint TerritoryId => 137;
    public uint CurrentJobId { get; init; } = 19;
    public int CurrentJobLevel { get; init; } = 38;
    public uint? EquippedMainHandId { get; init; } = 0;
    public Dictionary<uint, (int Rank, int Points)> Reputations { get; init; } = [];
    public (int Rank, int Points)? Reputation(uint tribeId) => Reputations.TryGetValue(tribeId, out var result) ? result : null;
    public IReadOnlySet<uint> UnlockedAetherytes { get; } = new HashSet<uint> { 2, 12, 109 };
    public IReadOnlySet<uint> AttunedCurrents { get; } = new HashSet<uint> { 2818204, 2818208, 2818210 };
    public IReadOnlySet<uint> FlyingZones { get; init; } = new HashSet<uint> { 19, 1 };
    public IReadOnlySet<uint> CompletedQuests { get; init; } = new HashSet<uint> { 66740, 70058, 66232 };
    public byte? Sequence(uint questId) => questId is 66747 or 66741 ? (byte)1 : null;
    public bool Completed(uint questId) => CompletedQuests.Contains(questId);
    public int InventoryCount(uint itemId, bool hqOnly = false) => hqOnly ? 0 : Currency.TryGetValue(itemId, out var held) ? held : itemId switch { 17836 => 1, 5352 => 2, 5280 => 1, _ => 0 };
    /// <summary>Simulated currency container; when set, it counts as read.</summary>
    public Dictionary<uint, int> Currency { get; init; } = [];
    public bool CurrencyContainerRead => Currency.Count > 0;
    public IReadOnlyCollection<uint> EquippedItems { get; init; } = [];
    public int JobLevel(ClassJob job) => Levels is null ? 72 : Levels.GetValueOrDefault(job.RowId);
    public bool? DutyUnlocked(ContentFinderCondition duty) => true;
    public bool? ItemUnlocked(Item item) => null;
    public ActivitySnapshot? Snapshot { get; init; }
    public ActivitySnapshot? Activities => Snapshot;
    public object? ModuleData { get; init; }
    public object? ModuleSnapshot => ModuleData;
    public string Key { get; init; } = "test0000test0000";
    public string CharacterKey => Key;
}
