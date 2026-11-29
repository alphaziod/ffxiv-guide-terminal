# Guide FFXIV Terminal 0.9.0

Plugin Dalamud API 15 et commande Linux `ffxiv-guide`. La commande utilise le personnage connecté. Les requêtes et les réponses passent par des fichiers locaux. Le plugin lit l’état du jeu. Sa seule action en jeu est la commande `carte`, qui pose un marqueur sur la carte et l’ouvre.

## Charger le plugin dans Dalamud

1. Lance FFXIV avec Dalamud.
2. Ouvre `/xlsettings`, puis **Experimental → Dev Plugin Locations**.
3. Ajoute le chemin complet de `GuideFFXIVTerminal.dll` (voir la compilation plus bas). Pour une mise à jour, remplace la DLL et le JSON dans le dossier déjà enregistré. Si le sélecteur de fichiers Wine demande un chemin Windows, le chemin Linux `/home/…` correspond normalement à `Z:\home\…`.
4. Si le plugin apparaît désactivé dans `/xlplugins`, active **Guide FFXIV Terminal**. Connecte ton personnage et lance une commande depuis ce dossier.

Exemple de chemin : `$HOME/Guide-FFXIV-Terminal/GuideFFXIVTerminal.dll`.

[Documentation Dalamud sur les plugins locaux](https://dalamud.dev/faq/getting-started/#how-do-i-hot-reload-my-plugin)

## Commandes

### Suivi des activités et économie (0.9)

| Commande | Rôle |
| --- | --- |
| `quotidien` · `hebdo` | Tableaux de bord du jour et de la semaine. Pour chaque activité : déblocage, éligibilité du job, complétion, récompense, compteur, limite, lieu. |
| `priorites [--objectif gils\|equipement\|pgs\|experience\|montures\|completion\|deblocages]` | Les 10 activités qui valent le plus la peine maintenant. Une activité verrouillée n’y apparaît jamais. |
| `reset` | Prochaines remises à zéro et minuteurs, à l’heure locale (changement d’heure compris). |
| `farm` · `endgame` | Activités répétables, contenus sans remise à zéro, collections, réputations, jobs, armes reliques ; fin de jeu débloquée ou terminée. |
| `contenus [TYPE]` | Contenus non débloqués, avec la quête, le PNJ, la zone, les coordonnées, l’éthérite et la sous-éthérite. |
| `gils` · `monnaies [toutes]` · `economie [--objectif GILS]` | Pistes classées en garanti, marché ou hasard. `monnaies` liste toutes les monnaies, y compris à zéro avec `toutes`. `economie` donne les conversions en objets revendables (gain net après taxe, ventes par jour, âge du relevé), une estimation des gils par heure avec ses hypothèses et le temps pour atteindre un objectif. |
| `activite NOM [fait\|+1\|annule]` | Détail d’une activité, ou note manuelle (`+1` pour les tickets, billets, défis comptés un par un). |

Chaque état indique sa fiabilité : **détecté** (lu en jeu), **calculé** (minuteur ou remise à zéro), **confirmé à la main** ou **non lisible**.
- Le guide n’annonce jamais une activité faite sans l’une des trois premières.
- Une activité verrouillée est marquée « pas encore disponible », avec ce qui manque.
- Une note manuelle expire seule à la remise à zéro suivante.
- Une valeur lue en jeu l’emporte sur une note contraire.
- Les notes sont gardées par personnage (clé anonyme) dans `activites.json`.

Le format JSON est décrit dans [docs/Schemas-JSON.md](Schemas-JSON.md).

```bash
./ffxiv-guide journal
./ffxiv-guide zone toutes
./ffxiv-guide zone toutes --bleues
./ffxiv-guide zone "Noscea orientale" --bleues
./ffxiv-guide zone --rouges
./ffxiv-guide zone --etherite "Port-aux-Vins"
./ffxiv-guide vol
./ffxiv-guide vol ici
./ffxiv-guide vol "Steppe d'Azim"
./ffxiv-guide suite "Hildibrand"
./ffxiv-guide quete "La joie de la chasse aux trésors"
./ffxiv-guide objet "Lingot de cuivre"
./ffxiv-guide objet "Celata pillée"
./ffxiv-guide butin "Sastasha"
./ffxiv-guide butin "Denn dent-d'orque" --mission "Sastasha"
./ffxiv-guide quete "Des plumes plus fortes que les épées"
./ffxiv-guide objectif "cartes au trésor 70"
./ffxiv-guide objectif "monture licorne"
./ffxiv-guide objectif "Sastasha"
./ffxiv-guide vente
./ffxiv-guide vente --min 5000
./ffxiv-guide transfo
./ffxiv-guide transfo "Minerai de cuivre"
./ffxiv-guide chasse
./ffxiv-guide carte quete "Mandataire de la hutte des Hawthorne"
./ffxiv-guide carte objet "Minerai de cuivre"
./ffxiv-guide carte vents ici
./ffxiv-guide carte chasse
./ffxiv-guide carte efface
./ffxiv-guide perso
```

- **suite** accepte un nom de catégorie du journal ou une quête de la suite. Avec une quête, la commande suit les liens du même genre dans le journal. La sortie donne la progression, les quêtes en cours et les quêtes restantes.
- **quete** accepte un nom ou un ID. La commande montre le départ et les prérequis connus, ou le texte de la prochaine étape quand le journal l’expose. Les embranchements alternatifs sont affichés comme des choix.
- **objet** indique les quantités de l’inventaire personnel et les sources connues. Pour une recette, il calcule les ingrédients manquants pour une fabrication. Le comptage couvre les sacs du personnage, les cristaux et les objets-clés.
- **butin** accepte un nom de boss ou de mission et affiche les objets par combat avec leur source et leur disponibilité en désynchronisé. Ajoute `--mission NOM` pour préciser l’instance. Les récompenses sans boss identifié ont leur propre section. La commande lit les tables locales d’Allagan Tools.
- **objectif** cherche un contenu, un job, une monture, une mascotte ou un objet. La demande « cartes au trésor niveau 70 » a une réponse dédiée qui tient compte de la quête de déblocage, des cartes possédées et des niveaux de récolte.
- **journal** affiche les quêtes ordinaires acceptées.
- **zone** donne la progression et le détail des quêtes restantes, avec leur lieu de départ, leurs blocages connus et les suites repérées dans le même groupe du journal. `zone toutes` affiche le bilan global, le pourcentage de quêtes faites et pas faites, le détail par extension (A Realm Reborn à Dawntrail) et les nombres par zone. `zone toutes --bleues` fait le même bilan pour les seules quêtes bleues. Sans nom de zone, la commande utilise la zone actuelle. `--etherite NOM` applique le filtre TP au bilan et au détail.
- **`--bleues`** limite le bilan et le détail aux quêtes à icône bleue. **`--rouges`** limite le détail aux blocages connus et garde le bilan complet de la sélection. Le guide indique le type d’icône d’origine pour chaque quête. Le total des quêtes bloquées distingue les bleues et les non bleues, dont les quêtes d’épopée.
- **vente** lit les sacs, les cristaux, l’arsenal, les sacoches et les servants ouverts pendant la session. Pour chaque objet échangeable, la commande demande les prix de ton monde d’origine à Universalis, retire la taxe de la ville la moins taxée cette semaine (0, 3 ou 5 %, indiquée dans la réponse) et compare avec la revente au PNJ. Une annonce que personne n’a achetée récemment est mise à part comme « prix douteux » et n’entre pas dans les totaux. Elle classe les objets à mettre en vente, les objets rentables mais lents à partir, ceux qui restent sous le seuil et ceux qui rapportent plus chez un PNJ. `--min GILS` règle le gain minimal (2 000 par défaut). Les meilleures transformations s’affichent à la fin.
- **transfo** cherche les recettes qui utilisent tes objets, ou un objet précis, et calcule le bénéfice : vente du produit taxe déduite, moins la valeur de tes ingrédients au marché et l’achat des ingrédients manquants. La difficulté est classée : prêt à fabriquer, acheter 1 à 3 composants, récolter, farmer une instance, ou source inconnue. Le niveau d’artisan, les livres de recettes, la spécialisation et les recettes expertes sont signalés.
- **chasse** lit les billets de chasse en cours, le nombre de cibles déjà vaincues et, pour chaque cible restante, sa zone, l’ALÉA éventuel et les positions relevées par Allagan Tools (« peut se trouver ici »). Pour les contrats d’élite, la commande ajoute les points d’apparition des marques de rang B de la zone. Ces points viennent des relevés communautaires de [HuntHelper](https://github.com/imaginary-png/HuntHelper) (licence MIT, voir `Plugin/Data/HuntSpawnPoints.LICENSE`).
- **carte** pose des marqueurs sur la carte du jeu et l’ouvre. Chaque commande remplace la précédente : `carte quete NOM` (départ ou étape en cours), `carte objet NOM` (points de récolte, de pêche ou vendeurs), `carte vents [ZONE|ici]` (vents éthérés et quêtes de vol manquants), `carte chasse` (cibles des billets), `carte zone NOM X Y` (un drapeau aux coordonnées données, ex. `carte zone "Solution Neuf" 22.3 16.7` ou `--coord 22.3 16.7`), `carte efface`. Chaque marqueur porte une petite icône de la carte du jeu : bourse pour un vendeur, pioche, marteau, hache ou faucille pour la récolte, poisson pour la pêche, tourbillon vert pour un vent éthéré, « ! » doré, bleu ou météore pour une quête, affiche de chasse, monstre d’élite ou étoile d’ALÉA. Le jeu affiche au plus 12 points par carte ; les autres sont listés dans la réponse.
- **perso** affiche ce que le guide lit du personnage : job, jobs et niveaux, monde, extension, Grande Compagnie, classe et cité de départ retenues (et les quêtes d’introduction qui le prouvent). C’est la commande à lancer quand un statut de quête surprend.
- **vol** liste les zones où le vol reste à débloquer. Donne un nom de zone ou `ici` pour afficher les vents manquants, leurs coordonnées et une éthérite à utiliser si elle est connue. Le détail donne aussi les quêtes de vol manquantes, dont le nombre de quêtes bleues, et le total des quêtes bleues restantes dans la zone.

La commande regroupe les quêtes par éthérite d’après les positions sur la carte. Elle lit la liste de tes téléportations pour afficher les TP disponibles et les éthérites à harmoniser. Quand une autre éthérite de la zone est disponible, elle l’indique. Elle peut aussi associer une partie de ville à l’éthérite principale via le réseau urbain.

Les fiches indiquent **accessible**, **accessible en changeant de job**, **bloquée**, **accessibilité à confirmer** ou **exclue** selon les conditions que le plugin peut lire. « Accessible en changeant de job » veut dire que le job actif ne convient pas mais qu’un autre job du personnage a le bon niveau : la fiche dit lequel. La classe et la cité de départ se déduisent de la quête d’ouverture de cité terminée (ManXxx002–004, une par classe), sinon de la valeur lue en mémoire. Les quotidiennes de peuple allié ne sont plus listées dans le détail des zones (elles ne comptent pas dans le bilan). Il vérifie les quêtes prérequises, les choix de quête, le job actuel, son niveau et la réputation des peuples alliés. Quand les points manquent, il indique le rang, le seuil et les points restants. La sélection quotidienne et certaines conditions scriptées se vérifient dans le jeu. [Icônes de quête sur le Lodestone](https://na.finalfantasyxiv.com/uiguide/know/faq-display/interface_npc_icon.html)

Le taux terminé prend pour total les quêtes uniques répertoriées. Les parts accessibles, bloquées, en cours et à confirmer sont calculées sur les quêtes restantes. Les quêtes encore verrouillées par un prérequis comptent dans le bilan, y compris les étapes suivantes d’une série. Le bilan indique le job actif et exclut les quotidiennes, répétables, saisonnières et variantes verrouillées par un choix déjà effectué. Il exclut aussi les quêtes d’introduction réservées à une autre classe ou une autre cité de départ que celles de ton personnage (par exemple « Premiers pas à la guilde des maîtres d’hast » si tu n’as pas commencé maître d’hast), ainsi que leurs suites. Chaque classe a deux parcours de quêtes : le parcours de départ (ClsXxx000/001/002, la quête demande d’être déjà de la classe) et le parcours « rejoindre plus tard » (ClsXxx999 « Premiers pas à la guilde… » puis 998/100/997). Le premier n’existe que pour ta classe de départ, le second que pour les autres classes : l’autre parcours est exclu avec ses suites. Les variantes de déblocage d’une classe que tu possèdes déjà (lue en jeu, quel que soit le job équipé) sont marquées « exclue (classe ou job déjà débloqué) » : la quête suivante ne les redemande pas. Posséder une classe ne marque pas ses quêtes comme faites. La règle est générique : elle lit `Quest.ClassJobUnlock` dans les données du client (une classe débloquée par plusieurs quêtes = variantes), pour toutes les classes de combat, d’artisanat et de récolte. Les quêtes de déblocage d’une classe demandent le niveau 10 de la classe de départ, et non d’être déjà de cette classe. Les zones utilisent les lieux de départ du client. Le bilan global inclut aussi les quêtes rattachées au journal dont le lieu manque.

La fiche d’une quête vérifie les conditions répertoriées. Le mandat d’initiation de Hawthorne reste à confirmer auprès de Qina lorsque le prérequis est validé mais que l’offre du PNJ est inconnue. Les conditions de départ de deux quêtes du Zodiaque complètent la table locale. [Mandat de Hawthorne](https://fr.finalfantasyxiv.com/lodestone/playguide/db/quest/f41e4150132/) · [L’âme des armes](https://fr.finalfantasyxiv.com/lodestone/topics/detail/36d368e37bfbb1d4eab1de9a12e565de720387a7) · [Dernier fragment d’un long voyage](https://fr.finalfantasyxiv.com/lodestone/topics/detail/8138a87332397c0530534ec4642084533535f4ac)

Pour le butin, le client indique si chaque mission autorise l’option **Sans restriction**. Dans une mission compatible, les coffres de boss restent disponibles en désynchronisé. Pour les autres sources, le guide affiche « désync à confirmer » quand leurs conditions précises manquent. La liste indique les objets répertoriés et leur mode possible, avec des chances d’obtention et des conditions de groupe qui peuvent varier. [Option Sans restriction](https://fr.finalfantasyxiv.com/uiguide/party/party-how/party_usparty.html) · [Règles des coffres de boss](https://fr.finalfantasyxiv.com/lodestone/topics/detail/ec7affcdb9614e69cb8903810c1f9741c00bc55d)

Le bilan de vol compte les éléments manquants sur le total de la zone. En A Realm Reborn, les zones de départ partagent le déblocage de l’épopée. Dans les extensions, le mod lit les harmonisations et les groupes de vol du personnage. [Guide officiel des vents éthérés](https://fr.finalfantasyxiv.com/game_manual/view/) · [Vol en A Realm Reborn](https://fr.finalfantasyxiv.com/lodestone/topics/detail/c7292355899ba4a73a772acc2d349cb618657cfa)

## Performances

Les calculs tournent sur un fil de basse priorité, séparé du jeu, qui dort entre deux requêtes. Les index lourds (sources d’objets, recettes, quêtes) sont construits une seule fois à la première commande qui en a besoin, puis réutilisés. Une requête déjà traitée n’est jamais recalculée, même si son fichier ne peut pas être supprimé. Les prix Universalis sont gardés 30 minutes et les taux de taxe 6 heures. Mesures sur les vraies tables du jeu, hors première construction des index : de 1 à 230 ms par commande.

Pour coller une réponse structurée dans ChatGPT, place `--json` avant la commande.

```bash
./ffxiv-guide --json suite "Hildibrand"
```

La commande cherche le dossier du plugin dans `~/.xlcore/pluginConfigs/GuideFFXIVTerminal/terminal`. Pour une installation dans un autre dossier, passe son chemin Linux dans la variable `FFXIV_GUIDE_DIR`.

## Couverture

Le catalogue utilise les données françaises du client. Les données du jeu couvrent les vendeurs en gils, la récolte, les points de pêche, les recettes et certaines récompenses de quête ou de haut fait. Quand Allagan Tools est installé, le mod repère automatiquement ses tables locales Lumina Supplemental. Il les lit comme des données pour ajouter les coffres et boss d’instance, les butins de monstres et leurs zones relevées, les ALÉA, les missions de servant et certains objets requis par des quêtes. La recherche de base fonctionne aussi avec le seul catalogue du jeu. Si un butin, une acquisition ou une condition scriptée manque dans les données locales, la commande affiche une limite ou un état inconnu. Une quête peut avoir des conditions spéciales en plus de ses prérequis de quête. Le « nombre restant » compte les entrées du journal dans la sélection, y compris les branches affichées. Les quantités d’objets répertoriées couvrent toute la quête. Pour une quête déjà en cours, le mod affiche le total connu et ton stock, car une étape précédente peut avoir consommé une partie des objets.

[Origine et couverture des tables Lumina Supplemental](https://github.com/Critical-Impact/LuminaSupplemental) · [Quête de chasse aux trésors](https://fr.finalfantasyxiv.com/lodestone/playguide/db/quest/66be24fd65b/) · [Carte en peau de gazelle](https://fr.finalfantasyxiv.com/lodestone/playguide/db/item/09c8a4f3d2d/) · [Portails d’Uznair](https://fr.finalfantasyxiv.com/lodestone/topics/detail/ce74e2ad1e57b12fe53b8ba0fd64915062c02ca7)

## Compiler et vérifier

Le plan du code, en anglais, est dans [ARCHITECTURE.md](ARCHITECTURE.md).

La DLL fournie a été compilée avec le SDK .NET 10 et les DLL locales de Dalamud 15.0.4.1. Le code du plugin est dans `Plugin/`.

```bash
dalamud_dir="$HOME/.xlcore/dalamud/Hooks/15.0.4.1"
dotnet build Plugin/GuideFFXIVTerminal.csproj -c Release -p:DalamudPath="$dalamud_dir"
python3 -m unittest discover -s tests -v
dotnet run --project tests/offline -p:DalamudPath="$dalamud_dir" -- "/chemin/vers/game/sqpack"
```

La dernière commande utilise les fichiers du jeu avec un personnage simulé. `tests/probe` est un outil d’exploration : `dotnet run --project tests/probe -p:DalamudPath="$dalamud_dir" -- "/chemin/vers/sqpack" quest 65757` affiche les colonnes d’une quête, `bench` mesure le temps de chaque commande. Ajoute le chemin local de `LuminaSupplemental.Excel.dll` après le chemin `sqpack` pour vérifier les tables complémentaires. Le chargement de la DLL, la lecture des billets de chasse et l’affichage des marqueurs se vérifient en jeu.
