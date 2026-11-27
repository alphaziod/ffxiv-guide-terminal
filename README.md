# Guide FFXIV Terminal

> **Sauvegarde personnelle.** Ce dépôt sert à garder une copie du code. Il n'y a pas de support, pas de release, et le projet n'accepte pas de contributions. Tu peux t'en inspirer librement.

Plugin [Dalamud](https://github.com/goatcorp/Dalamud) (API 15) pour **Final Fantasy XIV**, piloté depuis un terminal Linux. On tape une commande, le plugin lit l'état du personnage connecté et répond en texte (français), ou en JSON pour un assistant IA.

```text
$ ./ffxiv-guide zone toutes --bleues
Progression — 120/1698 terminées (7,1 %).
Par extension
A Realm Reborn — 95/511 faites (18,6 %) · 40 accessibles · 370 bloquées …
Heavensward    — 25/299 faites (8,4 %) · 30 accessibles · 240 bloquées …   (exemple)
```

## Ce que ça fait

| Commande | Rôle |
| --- | --- |
| `zone [ZONE\|toutes] [--bleues\|--rouges] [--etherite NOM]` | Progression des quêtes par zone, éthérite, extension et au total. Quêtes accessibles, bloquées (avec la raison), à confirmer. |
| `quete NOM\|ID` · `suite NOM` · `journal` | Une quête, une série, ou le journal : prérequis manquants, étape en cours, lieu de départ. |
| `vol [ZONE\|ici]` | Vents éthérés et quêtes de vol qui manquent. |
| `objet NOM` · `objectif NOM` · `butin BOSS\|MISSION` | Où trouver un objet, comment débloquer un contenu, butin par boss. |
| `vente [--min GILS]` | Ce qui vaut le coup d'être vendu au tableau des ventes (prix [Universalis](https://universalis.app), taxe de la semaine déduite). |
| `transfo [OBJET]` | Ce qu'on peut fabriquer de plus cher avec son inventaire, avec la difficulté (prêt, 1-3 achats, récolte, instance). |
| `chasse` | Cibles des contrats de chasse en cours et où elles peuvent être. |
| `carte quete\|objet\|vents\|chasse\|efface …` | Pose des marqueurs (petites icônes du jeu) sur la carte, un seul jeu à la fois. |
| `perso` | Ce que le guide lit du personnage, pour comprendre un statut surprenant. |
| `quotidien` · `hebdo` · `priorites` | Suivi des activités du jour et de la semaine (missions aléatoires, peuples alliés, Khloé, livraisons, mémoquartz…), avec la fiabilité de chaque état et ce qu'il vaut le plus la peine de faire. |
| `reset` · `farm` · `endgame` · `contenus` | Remises à zéro à l'heure locale, contenus à farmer, fin de jeu, contenus à débloquer avec la quête et le lieu. |
| `gils` · `monnaies` · `economie` | Portefeuille, toutes les monnaies, conversions en objets revendables, gils par heure et objectif financier. |
| `activite NOM [fait\|annule]` | Détail d'une activité, ou la noter faite à la main quand le jeu ne la rend pas lisible. |

Ajoute `--json` avant la commande pour une sortie structurée. Le détail de chaque commande est dans [docs/UTILISATION.md](docs/UTILISATION.md). [docs/Guide-FFXIV-ChatGPT.md](docs/Guide-FFXIV-ChatGPT.md) explique à un assistant IA comment s'en servir.

## Comment ça marche

```
terminal (ffxiv-guide, Python)  ──requests/<id>.json──▶  plugin dans le jeu (C#)
                                ◀──replies/<id>.json───  lit le personnage, répond
```

Le plugin n'a pas de fenêtre. Ses calculs tournent sur un fil de basse priorité qui dort entre deux commandes. Il ne modifie rien dans le jeu, sauf la commande `carte`, qui pose des marqueurs et ouvre la carte. Le plan du code (en anglais) est dans [ARCHITECTURE.md](ARCHITECTURE.md).

## Installer

Prérequis : FFXIV avec [XIVLauncher](https://goatcorp.github.io/) et Dalamud 15, le SDK .NET 10, Python 3.

```bash
dalamud_dir="$HOME/.xlcore/dalamud/Hooks/15.0.4.1"      # dossier des DLL de Dalamud
dotnet build Plugin/GuideFFXIVTerminal.csproj -c Release -p:DalamudPath="$dalamud_dir"
```

1. Copie `Plugin/bin/Release/net10.0-windows/GuideFFXIVTerminal.dll` et `GuideFFXIVTerminal.json` dans un dossier, avec le script `ffxiv-guide`.
2. En jeu : `/xlsettings` → **Experimental** → **Dev Plugin Locations**, ajoute le chemin de la DLL. Sous Wine, `/home/…` s'écrit `Z:\home\…`.
3. Active **Guide FFXIV Terminal** dans `/xlplugins`, connecte un personnage, puis :

```bash
./ffxiv-guide perso
./ffxiv-guide zone toutes --bleues
```

Le plugin trouve automatiquement les tables d'[Allagan Tools](https://github.com/Critical-Impact/InventoryTools) s'il est installé (butin, monstres, positions). Sans lui, la base fonctionne avec les seules données du jeu.

## Tester

```bash
python3 -m unittest discover -s tests -v
dotnet run --project tests/offline -p:DalamudPath="$dalamud_dir" -- "/chemin/vers/game/sqpack"
dotnet run --project tests/probe   -p:DalamudPath="$dalamud_dir" -- "/chemin/vers/game/sqpack" sweep
./tester-en-jeu.sh   # jeu lancé : chaque commande enregistrée dans resultats-tests/
```

Les tests hors jeu utilisent les vrais fichiers du jeu avec un personnage simulé.

## Limites connues

- Les conditions de quête scriptées (sélection des quotidiennes, certaines étapes) ne sont pas lisibles côté client : le guide les marque « à confirmer ».
- Les prix Universalis viennent des relevés des joueurs. Une annonce sans vente récente est classée « prix douteux ».
- Plusieurs marqueurs sur la carte utilisent les marqueurs temporaires du journal de récolte : ce comportement n'est pas documenté par le jeu.

## Crédits et données tierces

- [Dalamud](https://github.com/goatcorp/Dalamud), [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs) et [Lumina](https://github.com/NotAdam/Lumina) pour l'accès au jeu.
- Points d'apparition des marques de chasse : [HuntHelper](https://github.com/imaginary-png/HuntHelper), licence MIT (`Plugin/Data/HuntSpawnPoints.LICENSE`).
- Tables communautaires lues à l'exécution depuis l'installation d'[Allagan Tools](https://github.com/Critical-Impact/InventoryTools) (LuminaSupplemental, GPLv3). Elles ne sont pas incluses dans ce dépôt.
- Prix : API publique [Universalis](https://universalis.app).

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. Projet non officiel, sans lien avec Square Enix.
