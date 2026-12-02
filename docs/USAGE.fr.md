# Guide FFXIV Terminal — guide utilisateur

[English](USAGE.md) · **Français**

Assistant en lecture seule pour Final Fantasy XIV. Le plugin Dalamud lit ton personnage dans le jeu ; l'application
`ff14` et la commande `ffxiv-guide` montrent ce que tu as fait, ce qui reste et quoi faire ensuite. L'installation est
dans le [README](../README.fr.md#installer).

## 1. Premiers pas

1. Lance le jeu avec XIVLauncher et connecte un personnage. Dans `/xlplugins`, vérifie que **Guide FFXIV Terminal** est activé.
2. Dans un terminal, lance `ffxiv-guide diagnostic` : il vérifie le plugin et chaque source de données, et dit quoi faire s'il manque quelque chose.
3. Lance `ff14` pour ouvrir l'application. Mets-la sur un second écran pendant que tu joues.
4. Facultatif, une seule fois : `ffxiv-guide cache construire` construit l'index de recherche (tous les noms du jeu en quatre langues).

Après une mise à jour du plugin sous Linux/Wine, le jeu garde l'ancienne version tant que tu ne **désactives et
réactives** pas Guide FFXIV Terminal dans `/xlplugins`. `diagnostic` et `version` te le signalent.

## 2. L'application `ff14`

| Où | Ce que tu y trouves |
|---|---|
| **Barre du haut** | Connexion, personnage, job, zone ; **⌕ Rechercher** ; **✕ Marqueurs** (efface les marqueurs posés par le guide sur la carte du jeu). |
| **Accueil** | Échéances avec compte à rebours, activités quotidiennes et hebdomadaires, alertes, objectifs, quêtes en cours, vol dans la zone actuelle, favoris et pages récentes. Se rafraîchit tout seul (toutes les 3 minutes par défaut). |
| **Espaces** (rail de gauche) | Activités, Farm, Quêtes, Combat, Économie, Collections, Personnage, Spécial, Suivi, Réglages. Chaque espace a ses onglets et rouvre la page où tu l'as laissé. La liste complète est dans la [section 6](#6-référence-des-commandes). |
| **Barre du bas** | Accepte toujours une commande (`quete Hawthorne`, `vente --min 5000`) ou une question. |
| **Réglages** | Langue, couleur d'accent, densité, touche des marqueurs, fréquence de rafraîchissement, questions libres. |

### Touches

| Touche | Action |
|---|---|
| **Ctrl+K** | Recherche universelle : commandes, favoris et tous les noms du jeu (quêtes, objets, contenus, montures…), tolérante aux fautes et aux accents oubliés |
| **Alt+1…9** | Onglets de l'espace actuel |
| **Entrée** | Ouvre le panneau d'une ligne ; **Entrée** à nouveau lance son action principale |
| **Tab** | Autres actions du panneau (marquer sur la carte, copier les coordonnées, cocher une activité…) |
| **Échap** | Ferme le panneau |
| **Alt+← / Alt+→** | Précédent / suivant, avec filtre, tri, ligne et position de défilement |
| **F8** | Efface les marqueurs du guide sur la carte du jeu (réglable) |
| **Ctrl+B** | Replie le rail de gauche (petites fenêtres) |
| **F1** | Aide |

Seules les actions difficiles à annuler demandent une confirmation (reconstruire le cache, retirer un objectif ou une
note). Hors ligne, l'application réaffiche les réponses déjà vues pendant la session, et le dit.

## 3. Lire une réponse

Chaque valeur dit d'où elle vient :

* **détectée** — lue dans le jeu ;
* **calculée** — déduite de valeurs détectées ;
* **estimée** — avec l'hypothèse utilisée ;
* **manuelle** — saisie par toi ;
* **en cache** — avec la date de lecture ;
* **non lue** — avec la façon de la rendre lisible.

Les réponses d'économie utilisent [Universalis](https://universalis.app/) pour ton monde, ton centre de données et ta
région. Les prix sont gardés 30 minutes, les taux de taxe 6 heures.

## 4. Ce que le guide fait dans le jeu

Le guide ne joue jamais à ta place : il lit et explique. Ce qu'il change dans le jeu est seulement visuel :

* **Marqueurs de carte** — `carte` (et les actions « marquer » de l'application) posent un drapeau et jusqu'à
  12 marqueurs temporaires sur la carte du jeu, puis l'ouvrent. Refusé en instance, pendant un changement de zone ou
  une cinématique. **✕ Marqueurs** ou **F8** les efface.
* **Surbrillance** — `nettoyage` et le mode farm colorent des objets dans ton inventaire et dans la liste de livraison
  experte de la Grande Compagnie. Rien n'est déplacé, vendu ni jeté.

## 5. Mode farm

1. Dans `ff14`, ouvre **⚑ Farm** et choisis un farm (`farmdonjon` pour les donjons et les sceaux, `farmgils` pour les
   gils, avec trois choix par section : le plus rentable, le plus simple, entre les deux).
2. **Démarrer ce farm** ouvre la bonne fenêtre dans le jeu (mission, recette, carnet de récolte ou carte).
3. La barre d'infos du serveur affiche le compteur (par exemple « Sceaux +N »). Les objets à livrer ou à vendre sont
   en rouge dans le jeu : le plugin ne livre et ne vend jamais, tu cliques toi-même.
4. `farmdonjon stop` l'arrête ; `farmdonjon etat` montre où tu en es. Un farm expire après 6 heures sans changement
   d'inventaire ou au changement de jour de jeu.

## 6. Référence des commandes

Les noms de commandes restent en français dans toutes les langues. Dans l'application, chaque ligne ci-dessous est un
onglet ; dans un terminal, tape `ffxiv-guide COMMANDE`. Ajoute `--json` avant la commande pour une réponse structurée
(scripts, assistants IA) : `ffxiv-guide --json suite "Hildibrand"`.

### ✓ Activités

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `quotidien` | **Quotidiennes** — État des activités quotidiennes |  |
| `hebdo` | **Hebdomadaires** — Khloé, livraisons, mémoquartz et autres activités |  |
| `priorites` | **Priorités** — Activités à privilégier maintenant | `--objectif gils/equipement/pgs/experience/montures/completion/deblocages` |
| `reset` | **Remises à zéro** — Prochaines remises à zéro à l’heure locale |  |
| `actualites` | **Actualités FFXIV** — Événements, maintenances, lettres du producteur et annonces du Lodestone officiel | `--forcer` |
| `evenements [TEXTE]` | **Événements** — Événements saisonniers et collaborations |  |
| `farm` | **Farm illimité** — Contenus sans remise à zéro |  |

### ⚑ Farm

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `farmdonjon [DONJON OU stop]` | **Farm de donjon** — Farme l’équipement d’un donjon (ex. Château de Doma) pour la livraison experte : ouvre la mission, compte les sceaux obtenus. farm DONJON · farm stop · farm etat |  |
| `farmgils [TEXTE]` | **Farm de gils** — Méthodes de gils filtrées. Alias : farm gils | `--sans-craft`, `--solo`, `--sans-luck`, `--desync` |

### ✦ Quêtes

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `autour ici` | **Autour de moi** — Ce qu’il reste dans une zone : quêtes, vents, panoramas, ALÉA, marques, marchands, contenus |  |
| `journal` | **Journal** — Quêtes actuellement acceptées |  |
| `zone ici` | **Quêtes par zone** — Quêtes restantes et progression par zone ou éthérite |  |
| `zone toutes --bleues` | **Quêtes par zone** — Quêtes restantes et progression par zone ou éthérite |  |
| `zone ici --rouges` | **Quêtes par zone** — Quêtes restantes et progression par zone ou éthérite |  |
| `vol [ZONE]` | **Vents éthérés** — Vol débloqué, vents et quêtes manquantes |  |
| `exploration [ZONE OU EXTENSION]` | **Panoramas** — Carnet d’exploration | `--manquants`, `--carte` |
| `contenus [TYPE]` | **Contenus à débloquer** — Missions avec les conditions et lieux connus |  |

### ⚔ Combat

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `chasse` | **Cibles de chasse** — Ouvre la carte du jeu sur les cibles restantes | `--liste` |
| `endgame` | **Fin de jeu** — Contenus de fin de jeu débloqués et terminés |  |
| `contenus donjons` | **Contenus à débloquer** — Missions avec les conditions et lieux connus |  |
| `contenus defis` | **Contenus à débloquer** — Missions avec les conditions et lieux connus |  |
| `contenus raids` | **Contenus à débloquer** — Missions avec les conditions et lieux connus |  |
| `contenus donjons sans fond` | **Contenus à débloquer** — Missions avec les conditions et lieux connus |  |
| `reliques [JOB OU SÉRIE]` | **Reliques** — Progression des armes et étapes restantes |  |

### ¤ Économie

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `vente` | **À vendre** — Objets de l’inventaire rentables sur Universalis | `--min GILS` |
| `nettoyage [ACTION]` | **Nettoyage d’inventaire** — Simulation : quoi vendre au PNJ, quoi garder, places libérées et gils (rien n’est vendu) |  |
| `liste [ACTION]` | **Objets recherchés** — Ta liste d’objets recherchés (ajoute, retire, vide), avec la quantité voulue |  |
| `transfo [OBJET]` | **Transformations** — Produits rentables et difficulté de fabrication |  |
| `gils` | **Gils** — Solde et pistes garanties, marché ou hasard |  |
| `monnaies [toutes]` | **Monnaies** — Monnaies et plafonds |  |
| `economie` | **Conversions** — Conversions, gains nets et objectif financier | `--objectif GILS` |
| `arbitrage [TEXTE]` | **Arbitrage** — Objets à acheter ailleurs pour revendre sur son monde | `--budget GILS`, `--marge GILS` |
| `ventes [SERVANT]` | **Annonces des servants** — Objets en vente et concurrence |  |

### ◆ Collections

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `collection [TYPE OU NOM]` | **Collections** — Montures, mascottes, tenues, emotes et autres collections | `--manquants`, `--sans-chance`, `--facile`, `--solo`, `--obtenus` |
| `collection montures` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `collection mini-familiers` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `collection coiffures` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `collection emotes` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `collection orchestrions` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `collection titres` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `collection cadres` | **Collections** — Montures, mascottes, tenues, emotes et autres collections |  |
| `triple-triade [NOM]` | **Triple Triade** — Cartes, adversaires et tournois | `--manquants` |
| `hauts-faits [FILTRE]` | **Hauts faits** — Progression, objectifs proches et récompenses | `--proches`, `--recompenses` |
| `mirage [NOM OU bahut]` | **Mirages** — Prisme, bahut, planches et apparences | `--manquants` |

### ☺ Personnage

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `perso` | **Profil et jobs** — Job, zone, niveaux et progression du personnage |  |
| `equipement` | **Équipement porté** — Niveau d’objet par pièce, matérias, emplacements libres et améliorations possibles |  |
| `allies [PEUPLE]` | **Peuples alliés** — Rangs, réputation, quêtes et vendeurs |  |
| `compagnie [TEXTE]` | **Grande Compagnie** — Grade, promotion, sceaux et escadron |  |
| `chocobo [TEXTE]` | **Chocobo** — Niveau, compétences et bardes |  |
| `compagnons [MISSION]` | **Compagnons de mission** — Compagnons et alliés de l’Écho |  |
| `inventaire [OBJET]` | **Inventaire et servants** — Objets dans les espaces lus, dont les servants ouverts |  |

### ✧ Spécial

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `eureka [TEXTE]` | **Eurêka** — Niveau élémentaire, zones, monnaies et reliques |  |
| `bozja [TEXTE]` | **Bozja** — Résistance, actions oubliées et monnaies |  |
| `croissant [TEXTE]` | **Croissant occulté** — Progression, jobs fantômes et monnaies |  |
| `ile [TEXTE]` | **Île de félicité** — Rang, ressources et déblocages |  |
| `cosmique [TEXTE]` | **Exploration cosmique** — Progression, missions et monnaies |  |
| `mage-bleu [SORT]` | **Mage bleu** — Sorts appris, manquants et sources | `--manquants` |
| `peche [POISSON OU ZONE]` | **Pêche** — Poissons, points et conditions de pêche | `--manquants`, `--carte` |
| `logement [QUARTIER]` | **Logement** — Loterie, prix et conditions |  |

### ◷ Suivi

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `suivi [ACTION]` | **Objectifs suivis** — Voir ou modifier les objectifs persistants |  |
| `progression [PÉRIODE]` | **Bilan de progression** — Changements depuis un relevé |  |
| `historique [TEXTE]` | **Relevés du personnage** — Relevés de progression enregistrés |  |
| `alertes [TEXTE]` | **Alertes du moment** — Servants, plafonds et remises à zéro |  |

### ⚙ Réglages

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `cache statut` | **Cache statique** — Construire, actualiser, reconstruire ou annuler le cache |  |
| `diagnostic` | **Diagnostic** — Vérifie le plugin et la disponibilité des sources |  |
| `perf` | **Performances en jeu** — Mesure FPS, temps pris au fil du jeu par chaque commande et mémoire (perf --debut, puis perf) | `--debut` |
| `version` | **Versions** — Versions du terminal, du plugin et du jeu |  |

### Autres commandes (terminal ou recherche)

| Commande | Ce qu'elle fait | Options |
|---|---|---|
| `activite NOM` | **Fiche activité** — Consulter ou noter une activité | `--fait`, `--annule`, `--plus-un` |
| `butin BOSS OU MISSION` | **Butin de mission** — Objets par boss et disponibilité en désynchronisé | `--mission NOM` |
| `carte [NOM]` | **Carte du jeu** — Pose ou retire les marqueurs de Guide FFXIV |  |
| `gainfarm [ACTION]` | **Suivi du farm** — Suit les gils gagnés pendant un farm (demarre, arrete) ; affiché sur la page Farm de gils |  |
| `investissement BUDGET` | **Investissement** — Objets à revendre selon un budget |  |
| `liquidite OBJET` | **Liquidité** — Fréquence et stabilité des ventes | `--hq` |
| `mission NOM OU ID` | **Fiche de mission** — Taille du groupe, renforts, déblocage, récompenses, roulettes et restrictions d’une mission |  |
| `monnaie NOM OU ID` | **Fiche monnaie** — Solde, plafond, marchands et objets échangeables contre une monnaie |  |
| `objectif NOM` | **Recherche de déblocage** — Accéder à un contenu ou obtenir une récompense |  |
| `objet NOM OU ID` | **Fiche objet** — Inventaire et sources d’obtention d’un objet |  |
| `prix OBJET` | **Prix par monde** — Relevés Universalis par monde | `--hq` |
| `quete NOM OU ID` | **Fiche quête** — État, lieu et prérequis d’une quête |  |
| `suite NOM` | **Séries de quêtes** — Progression d’une suite ou catégorie |  |
| `vendeur OBJET` | **Vendeurs PNJ** — Prix et points de vente chez les PNJ |  |

## 7. Langues

Les réponses sont en **français, anglais, allemand ou japonais**, avec les noms de quêtes, d'objets et de zones dans
la même langue. Choix : `--langue fr`, la variable `FFXIV_GUIDE_LANG`, ou Réglages → Langue dans `ff14`. Par défaut :
la langue du système, sinon l'anglais.

## 8. Plusieurs personnages

Chaque personnage a ses objectifs, son historique, ses caches et ses notes, rangés sous une clé anonyme (jamais son
nom). Monde d'origine, monde actuel, centre de données et région sont détectés ; changer de personnage ne mélange rien.

## 9. Dépannage

| Symptôme | Quoi faire |
|---|---|
| « Pas de signe de vie » du plugin | Lance le jeu, connecte-toi, active Guide FFXIV Terminal dans `/xlplugins`. |
| Le jeu utilise encore une ancienne version | `/xlplugins` → désactive puis réactive Guide FFXIV Terminal. |
| Le terminal ne trouve pas le plugin | Renseigne `FFXIV_GUIDE_DIR`, ou `"bridge"` dans `config.json` (`%APPDATA%\ffxiv-guide\` sous Windows, `~/.config/ffxiv-guide/` sous Linux). |
| La recherche ne trouve aucun nom du jeu | Lance une fois `cache construire`. |
| Autre chose | `ffxiv-guide diagnostic`, puis `ffxiv-guide version`. |

## 10. Couverture et limites

Le catalogue utilise les données du client du jeu : vendeurs en gils, récolte, points de pêche, recettes et certaines
récompenses de quête ou de haut fait. Quand [Allagan Tools](https://github.com/Critical-Impact/InventoryTools) est
installé, ses tables locales ajoutent les coffres et boss d'instance (`butin`), les butins de monstres et leurs zones,
les ALÉA, les missions de servant et certains objets requis par des quêtes. Si un butin, une source ou une condition
scriptée manque dans les données locales, la réponse affiche une limite ou un état inconnu plutôt qu'une supposition.
Une quête peut avoir des conditions spéciales en plus de ses prérequis de quête.
