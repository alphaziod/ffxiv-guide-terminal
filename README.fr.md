# Guide FFXIV Terminal

[English](README.md) · **Français**

Assistant **en lecture seule** pour **Final Fantasy XIV**, utilisable depuis un terminal sous **Windows** ou **Linux**.
Un plugin [Dalamud](https://github.com/goatcorp/Dalamud) (API 15) lit l'état de ton personnage dans le jeu ; deux
commandes y répondent dans le terminal :

* `ff14` — application compagnon dans le terminal : tableau de bord, espaces de jeu, fiches liées, recherche
  universelle et bouton « Effacer les marqueurs » ; elle accepte aussi commandes et questions en français ;
* `ffxiv-guide` — la même chose, en ligne de commande, avec `--json` pour les scripts et les assistants IA.

Le guide ne joue pas à ta place : il ne fait que lire et expliquer (seule la commande `carte` pose des marqueurs
sur la carte du jeu). Les réponses sont en **français, anglais, allemand ou japonais** (les quatre langues de la
recherche d’équipe), avec les noms de quêtes, d’objets et de zones dans la même langue ; les noms de commandes restent
en français. Choix : `--langue fr`, la variable `FFXIV_GUIDE_LANG`, ou Réglages → Langue dans `ff14` (par défaut : la
langue du système, sinon l’anglais).

## Ce que ça fait

| Domaine | Commandes |
| --- | --- |
| Quêtes et déblocages | `zone`, `quete`, `suite`, `journal`, `vol`, `objectif`, `contenus` |
| Activités | `quotidien`, `hebdo`, `priorites`, `reset`, `farm`, `endgame`, `activite` |
| Collections | `collection [montures\|mini-familiers\|emotes\|coiffures\|orchestrions\|cartes\|accessoires\|lunettes\|bardes\|souvenirs]` avec `--manquants`, `--sans-chance`, `--facile` ; `hauts-faits`, `exploration`, `peche`, `mage-bleu`, `triple-triade` |
| Personnage | `perso`, `allies`, `compagnie`, `chocobo`, `compagnons`, `mirage`, `reliques`, `inventaire` |
| Contenus spéciaux | `eureka`, `bozja`, `croissant`, `ile`, `cosmique`, `evenements`, `logement` |
| Zones et missions | `autour [ZONE\|ici]` (ce qu'il reste dans une zone, par catégorie), `mission NOM` (taille, renforts, déblocage, récompenses) |
| Vie du jeu | `actualites` (Lodestone officiel : événements, maintenances, lettres du producteur, état des mondes ; sans le jeu) |
| Économie (Universalis) | `vente`, `transfo`, `prix`, `liquidite`, `arbitrage`, `investissement`, `vendeur`, `ventes`, `farm gils`, `economie`, `gils`, `monnaies` |
| Suivi | `historique`, `progression [aujourd'hui\|semaine\|mois]`, `suivi` (objectifs), `alertes`, `ff14 --veille` (notifications) |
| Carte du jeu | `chasse`, `carte quete\|objet\|vents\|zone\|efface` (`carte zone "Solution Neuf" 22.3 16.7`), `exploration --carte`, `peche --carte` |

Chaque valeur dit d'où elle vient : **détecté** (lu dans le jeu), **calculé**, **estimé** (avec l'hypothèse),
**manuel**, **en cache** (avec la date du relevé) ou **non lu** (avec la façon de le rendre lisible).
Guide utilisateur complet : [docs/USAGE.fr.md](docs/USAGE.fr.md).

## Prérequis

| Quoi | Obligatoire ? | Pourquoi |
|---|---|---|
| [XIVLauncher](https://goatcorp.github.io/) avec [Dalamud](https://github.com/goatcorp/Dalamud) (API 15) | **Oui** | Le plugin lit l'état du personnage dans le jeu. |
| Python 3.10+ (avec `uv` ou `pipx` conseillé) | Seulement sans les exécutables | Pour installer `ff14` et `ffxiv-guide` depuis les sources. Les exécutables des releases n'en ont pas besoin. |
| [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) | Non | Pour la commande `butin` (butin par boss et par donjon) : ses tables sont lues si le plugin est installé ; rien n'est inclus. |

## Installer

### 1. Le plugin (Windows et Linux)

1. En jeu : `/xlsettings` → **Experimental** → **Custom Plugin Repositories**, ajoute
   `https://raw.githubusercontent.com/alphaziod/ffxiv-guide-terminal/main/repo.json`, coche-le, enregistre.
2. `/xlplugins` → cherche **Guide FFXIV Terminal** → installer.

### 2. Les commandes `ff14` et `ffxiv-guide`

**Windows** (CMD, PowerShell 5.1 ou 7, Windows Terminal) — au choix :

* archive portable `ffxiv-guide-windows-x64.zip` de la [dernière release](https://github.com/alphaziod/ffxiv-guide-terminal/releases/latest) :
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

### L’application `ff14`

Pensée pour un écran secondaire pendant la partie :

* **Barre du haut** : connexion, personnage, job, zone ; **⌕ Rechercher** (Ctrl+K) ; **✕ Marqueurs**, toujours
  visible, efface en un clic les marqueurs posés par le guide sur la carte du jeu (touche **F8**, réglable). Le
  message de réussite n’apparaît que si le plugin a confirmé ; plugin déconnecté = message clair, rien d’envoyé.
* **Accueil** : échéances avec compte à rebours, activités du jour et de la semaine (barre de progression et ce qui
  reste), alertes, objectifs, quêtes en cours, vol de la zone actuelle, favoris et pages récentes. Tout se met à jour
  seul (toutes les 3 minutes par défaut) ; chaque carte ouvre sa vue.
* **Espaces** (rail de gauche) : Activités, Farm, Quêtes, Combat, Économie, Collections, Personnage, Spécial, Suivi,
  Réglages. Chaque espace a ses onglets (**Alt+1…9**) et rouvre la page qu’on y avait laissée.
* **Vues adaptées** : checklist des activités (à faire d’abord, verrouillé à la fin, échéance « dans 2 h 10 »),
  vol par extension avec progression par zone, vents et quêtes de vol d’une zone, quêtes d’une zone, journal,
  points marqués (nom, zone, coordonnées ; nombre vérifié avec la réponse du plugin), fiches quête et objet avec
  leurs liens (prérequis, objets demandés, vendeurs, prix…), tableaux triables et filtrables pour le reste.
* **Entrée** sur une ligne ouvre son volet (détails et actions) ; **Entrée** encore lance l’action principale ;
  **Tab** atteint les autres actions (marquer, copier les coordonnées, noter une activité faite…) ; **Échap** ferme
  le volet. **Alt+← / Alt+→** reviennent en arrière ou en avant avec le filtre, le tri, la ligne et le défilement.
* **Recherche universelle** (Ctrl+K) : commandes, favoris et — après `cache construire` — tous les noms du jeu en
  français, anglais, allemand et japonais (quêtes, objets, missions, montures, mini-familiers, orchestrions,
  hauts faits, lieux…), tolérante aux fautes et aux accents oubliés. Sans index, elle propose de chercher le texte
  comme quête ou objet.
* La barre du bas accepte toujours une commande (`quete Hawthorne`, `vente --min 5000`) ou une question.
* **Réglages** : couleur d’accent, densité, touche des marqueurs, rythme d’actualisation, questions libres (prompt ChatGPT ou Claude).
* Fenêtre réduite : le rail se réduit à des icônes puis se replie (**Ctrl+B**), les colonnes secondaires
  disparaissent avant que les noms soient tronqués.

Seules les actions difficiles à défaire demandent confirmation (reconstruire le cache, retirer un objectif ou une
note). Les favoris sont dans `favoris-tui.json` et les réglages dans `config.json` (dossier de réglages). Hors
ligne, le cockpit réaffiche les réponses déjà vues pendant la session en le signalant.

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
* Les questions libres dans `ff14` (et tout ce que le guide ne sait pas traiter) donnent par défaut un **prompt à
  copier-coller dans ChatGPT** : la question, le job, la zone, le monde d'origine et les données du guide utiles
  (fiche de l'objet cité, prix, page ouverte). Il est copié dans le presse-papiers ; **rien n'est envoyé** par `ff14`.
  Réglages → « Questions libres avec Claude » (ou `"assistant": "claude"` dans config.json) utilise
  [Claude Code](https://claude.com/claude-code) à la place, s'il est installé.

## Développement

Maintenance : lire d'abord [AGENTS.md](AGENTS.md) (en anglais : architecture, règles, release).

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
* Les noms de commandes et leurs mots-clés restent en français dans toutes les langues.

## Crédits et données tierces

* [Dalamud](https://github.com/goatcorp/Dalamud), [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs), [Lumina](https://github.com/NotAdam/Lumina).
* Points d'apparition des marques de chasse : [HuntHelper](https://github.com/imaginary-png/HuntHelper), MIT (`Plugin/Data/HuntSpawnPoints.LICENSE`).
* Tables d'[Allagan Tools](https://github.com/Critical-Impact/InventoryTools) (LuminaSupplemental, GPLv3) lues à l'exécution si Allagan Tools est installé ; non incluses.
* Prix : [Universalis](https://universalis.app). Logement : [PaissaDB](https://zhu.codes/paissa).

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. Projet non officiel, sans lien avec Square Enix.
