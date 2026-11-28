# Guide FFXIV Terminal

Assistant **en lecture seule** pour **Final Fantasy XIV**, utilisable depuis un terminal sous **Windows** ou **Linux**.
Un plugin [Dalamud](https://github.com/goatcorp/Dalamud) (API 15) lit l'état de ton personnage dans le jeu ; deux
commandes y répondent dans le terminal :

* `ff14` — cockpit de jeu dans le terminal, avec un tableau de bord, des menus et une barre qui accepte
  les commandes et les questions en français ;
* `ffxiv-guide` — la même chose, en ligne de commande, avec `--json` pour les scripts et les assistants IA.

Le guide ne joue pas à ta place : il ne fait que lire et expliquer (seule la commande `carte` pose des marqueurs
sur la carte du jeu). Les réponses sont en français.

> *English: read-only FFXIV assistant for the terminal (Windows and Linux). Install the plugin from the custom
> Dalamud repository below, then the `ff14` / `ffxiv-guide` commands. Answers are in French for now; item and quest
> names follow your game data.*

## Ce que ça fait

| Domaine | Commandes |
| --- | --- |
| Quêtes et déblocages | `zone`, `quete`, `suite`, `journal`, `vol`, `objectif`, `contenus` |
| Activités | `quotidien`, `hebdo`, `priorites`, `reset`, `farm`, `endgame`, `activite` |
| Collections | `collection [montures\|mini-familiers\|emotes\|coiffures\|orchestrions\|cartes\|accessoires\|lunettes\|bardes\|souvenirs]` avec `--manquants`, `--sans-chance`, `--facile` ; `hauts-faits`, `exploration`, `peche`, `mage-bleu`, `triple-triade` |
| Personnage | `perso`, `allies`, `compagnie`, `chocobo`, `compagnons`, `mirage`, `reliques`, `inventaire` |
| Contenus spéciaux | `eureka`, `bozja`, `croissant`, `ile`, `cosmique`, `evenements`, `logement` |
| Économie (Universalis) | `vente`, `transfo`, `prix`, `liquidite`, `arbitrage`, `investissement`, `vendeur`, `ventes`, `farm gils`, `economie`, `gils`, `monnaies` |
| Suivi | `historique`, `progression [aujourd'hui\|semaine\|mois]`, `suivi` (objectifs), `alertes`, `ff14 --veille` (notifications) |
| Carte du jeu | `chasse`, `carte quete\|objet\|vents\|efface`, `exploration --carte`, `peche --carte` |

Chaque valeur dit d'où elle vient : **détecté** (lu dans le jeu), **calculé**, **estimé** (avec l'hypothèse),
**manuel**, **en cache** (avec la date du relevé) ou **non lu** (avec la façon de le rendre lisible).
Le détail est dans [docs/UTILISATION.md](docs/UTILISATION.md).

## Installer

### 1. Le plugin (Windows et Linux)

1. En jeu : `/xlsettings` → **Experimental** → **Custom Plugin Repositories**, ajoute
   `https://raw.githubusercontent.com/alphaziod/guide-ffxiv-terminal/main/repo.json`, coche-le, enregistre.
2. `/xlplugins` → cherche **Guide FFXIV Terminal** → installer.

### 2. Les commandes `ff14` et `ffxiv-guide`

**Windows** (CMD, PowerShell 5.1 ou 7, Windows Terminal) — au choix :

* archive portable `ffxiv-guide-windows-x64.zip` de la [dernière release](https://github.com/alphaziod/guide-ffxiv-terminal/releases/latest) :
  décompresse, puis lance `ff14.exe` (aucune dépendance) ;
* ou avec Python 3.10+ : télécharge le dépôt, puis
  `powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -AddToPath` (installation pour ton seul compte, sans droits
  administrateur ; `-Uninstall` pour retirer).

**Linux** (bash, zsh, fish…) — au choix :

* archive portable `ffxiv-guide-linux-x64.tar.gz` de la dernière release ;
* ou `sh scripts/install.sh` depuis le dépôt (utilise `uv`, `pipx` ou un environnement privé ; sans root ;
  `--uninstall` pour retirer). Python 3.10+ requis.

Mise à jour : relance l'installateur (ou remplace l'archive). Les réglages, objectifs et historiques sont conservés.

### 3. Essayer

```text
ff14                       # l'application
ff14 priorites             # une réponse directe
ffxiv-guide --json hebdo   # sortie structurée
ff14 --veille              # notifications (servants, plafonds, remises à zéro, objectifs)
```

Dans le cockpit, **Ctrl+P** ouvre la palette, **Ctrl+B** les menus et **F6** la barre de commande.
Dans cette barre, **→** complète une suggestion et **↑** rappelle une saisie. Dans les tableaux,
clique sur un en-tête pour trier ou utilise **Ctrl+S** sur la colonne active. **Ctrl+F** filtre, **F2** ouvre
le détail, **Ctrl+D** garde la commande dans les favoris et **F4** ouvre l’historique de la session.
**Alt+←** revient à la vue précédente. Un objet souligné ouvre sa fiche et une coordonnée soulignée
propose d’ouvrir la carte du jeu. La vue **Texte** garde les lignes originales du guide.

Les favoris sont stockés dans `favoris-tui.json`, dans le dossier de réglages. Le cockpit garde les derniers
résultats en mémoire et indique leur âge quand il les réutilise hors ligne. Le cockpit lit localement le nom
du personnage si le plugin le fournit. La sortie de `ffxiv-guide perso` garde son format historique.

Le terminal trouve tout seul le dossier du plugin (XIVLauncher Windows, XIVLauncher.Core, Flatpak, Steam/Proton,
XIV on Mac). Pour un autre emplacement : variable `FFXIV_GUIDE_DIR`, ou `"bridge"` dans le fichier de réglages
(`%APPDATA%\ffxiv-guide\config.json` sous Windows, `~/.config/ffxiv-guide/config.json` sous Linux).

## Plusieurs personnages, mondes et régions

* Chaque personnage a ses propres objectifs, historiques, caches et notes, rangés sous une clé anonyme (empreinte de
  l'identifiant du personnage, jamais son nom). Changer de personnage ne mélange rien.
* Le monde d'origine, le monde actuel (voyage), le centre de données et la région sont détectés ; l'économie cherche
  sur ton monde, ton centre de données et ta région, quels qu'ils soient (Europe, Amérique du Nord, Japon, Océanie).
* `perso` affiche aussi la langue et la version du client.

## Vie privée

* Les données du personnage restent sur ta machine : le dialogue terminal ↔ plugin passe par des fichiers locaux.
* Seuls des identifiants d'objets ou de mondes sont envoyés aux services publics utilisés pour les prix (Universalis)
  et le logement (PaissaDB). Aucun nom de personnage.
* Les questions libres dans `ff14` passent par [Claude Code](https://claude.com/claude-code) **s'il est installé** ;
  sinon elles sont simplement désactivées. `/ia off` les coupe.

## Développement

Prérequis : SDK .NET 10, Python 3.10+, les DLL de Dalamud.

```bash
dalamud_dir=/chemin/vers/dalamud/Hooks/<version>          # ou l'archive dalamud-distrib
dotnet build Plugin/GuideFFXIVTerminal.csproj -c Release -p:DalamudPath="$dalamud_dir"
python3 -m unittest discover -s tests                     # terminal
dotnet run --project tests/offline -c Release -p:DalamudPath="$dalamud_dir" -- "/chemin/vers/game/sqpack"
python3 scripts/tester_en_jeu.py                          # jeu lancé : chaque commande → resultats-tests/
python3 scripts/check_privacy.py                          # avant chaque push
```

Plan du code : [ARCHITECTURE.md](ARCHITECTURE.md). Écrire une commande : [docs/MODULES.md](docs/MODULES.md).
La CI GitHub compile le plugin, teste le terminal sous Linux, Windows et macOS (bash, zsh, fish, CMD, PowerShell 5.1 et 7)
et refuse tout fichier contenant un chemin ou une donnée personnelle. Une étiquette `vX.Y.Z` publie une release avec les
archives, les exécutables et les sommes de contrôle.

## Limites connues

* Certaines données ne sont lisibles qu'à certains moments : inventaires des servants (après les avoir ouverts),
  prisme mirage et bahut (après ouverture), contenus spéciaux (dans la zone), hauts faits (fenêtre ouverte une fois).
  Le guide garde alors un cache daté et le dit.
* Le client ne contient ni les dates de fin des événements, ni les fenêtres horaires et météo de la pêche : le guide
  ne les invente pas.
* Les prix Universalis viennent des relevés des joueurs : une annonce sans ventes récentes n'est jamais recommandée.
* Les réponses sont en français ; la recherche par nom utilise les données du client.

## Crédits et données tierces

* [Dalamud](https://github.com/goatcorp/Dalamud), [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs), [Lumina](https://github.com/NotAdam/Lumina).
* Points d'apparition des marques de chasse : [HuntHelper](https://github.com/imaginary-png/HuntHelper), MIT (`Plugin/Data/HuntSpawnPoints.LICENSE`).
* Tables d'[Allagan Tools](https://github.com/Critical-Impact/InventoryTools) (LuminaSupplemental, GPLv3) lues à l'exécution si Allagan Tools est installé ; non incluses.
* Prix : [Universalis](https://universalis.app). Logement : [PaissaDB](https://zhu.codes/paissa).

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. Projet non officiel, sans lien avec Square Enix.
