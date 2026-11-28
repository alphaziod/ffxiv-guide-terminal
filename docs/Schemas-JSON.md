# Schémas JSON — Guide FFXIV Terminal 1.0

`ffxiv-guide --json COMMANDE` affiche la réponse brute du plugin :

```json
{ "ok": true, "lines": ["…texte affiché…"], "data": { … } }
```

- `ok` (booléen) : `false` si la commande a échoué. `lines` contient alors l’explication.
- `lines` (liste de textes) : exactement ce que la commande affiche sans `--json`.
- `data` : présent seulement pour les commandes ci-dessous. Les noms de champs sont en camelCase.
- Champs ajoutés en 0.9 : `deblocage`, `eligibilite`, `recompense`, `compteur`, `limite`, `lieu`, `objectifs`. Les champs de la 0.8 sont conservés.

## Activité (`quotidien`, `hebdo`, `priorites`, `activite`)

`data` est une liste d’objets :

| Champ | Type | Sens |
| --- | --- | --- |
| `cle` | texte | Identifiant à passer à `activite` (`mini-cactpot`, `roulette-5`…). |
| `nom` | texte | Nom affiché. |
| `categorie` | texte | `quotidien`, `hebdo`, `repetable` ou `farm`. |
| `etat` | texte | `fait`, `à faire`, `en cours`, `en attente`, `répétable`, `à vérifier` ou `pas encore disponible`. |
| `fiabilite` | texte | `détecté` (lu en jeu), `calculé`, `confirmé à la main` ou `non lisible`. |
| `progression` | texte | État lisible : vignettes, quêtes restantes, prochaine ouverture… |
| `reset` | date ISO (UTC) ou `null` | Fin de la période en cours. `null` pour un minuteur personnel. |
| `resetLocal` | texte ou `null` | La même date à l’heure locale du terminal, avec le délai restant. |
| `valeur` | entier 1-5 | Intérêt utilisé par `priorites`. |
| `dureeMinutes` | entier | Durée approximative. |
| `gain` | texte | Récompenses. |
| `commentFaire` | texte | Démarche. |
| `deblocage` | texte ou `null` | Comment l’activité se débloque, ou ce qui manque (quête, PNJ, lieu, éthérite). |
| `eligibilite` | texte ou `null` | Si le job ou l’équipement actuel convient. |
| `recompense` | texte ou `null` | Si la récompense de la période est encore disponible. |
| `compteur` | texte `"n/max"` ou `null` | Tentatives ou récompenses comptées sur la période. |
| `limite` | texte ou `null` | Plafond de l’activité. |
| `lieu` | texte ou `null` | PNJ, zone, coordonnées, éthérite et sous-éthérite quand le client les fournit. |
| `objectifs` | liste de textes | Parmi `gils`, `equipement`, `pgs`, `experience`, `montures`, `completion`, `deblocages`. |

Règles :

- Une activité `pas encore disponible` n’est jamais renvoyée par `priorites`.
- Une activité `non lisible` n’est jamais `fait` sans note manuelle.

## `reset`

Liste de `{ nom, utc, local, fiabilite }`. `utc` et `local` sont des dates ISO.

## `monnaies`

Liste de `{ objet, nom, quantite, plafond }`. Elle contient toutes les monnaies, soldes à zéro compris.

## `gils`

`{ gils, pistes: [{ nom, etat, detail, nature }] }`, où `nature` vaut `garanti`, `marché` ou `hasard`.

## `economie`

| Champ | Contenu |
| --- | --- |
| `gils` | Gils en poche. |
| `taxe` | Taxe de vente déduite (0,00 à 0,05). |
| `conversions` | Liste de `{ monnaie, solde, objet, cout, quantite, gilsParUnite, ventesParJour, releve, valeurEstimee, nature }`. |
| `garantis` | Liste de `{ cle, texte, gilsParHeure }`. |
| `gilsParHeure` | Liste de `{ methode, gils, hypothese }`. |
| `objectif` | Montant visé en gils, ou `null`. |
| `conversionImmediate` | Total estimé des conversions possibles tout de suite. |

## `farm`, `endgame`

Liste de `{ contenu, total, debloques, termines }`. `endgame` ajoute `aTerminer`, la liste des missions débloquées jamais terminées.

## `contenus`

Liste de `{ type, mission, niveau, niveauObjet, deblocage }`. Le champ `deblocage` contient la quête, le PNJ, la zone, les coordonnées et l’éthérite quand le client les décrit.

## `carte …` et `chasse`

`{ titre, places, points: [{ nom, zone, x, y, nature }], ailleurs: [{ nom, zone, x, y }], efface }`. `places` est le nombre
de points réellement envoyés à la carte du jeu ; il est égal à `points.length` et au nombre annoncé dans la première
ligne. `ailleurs` liste les points d’autres cartes, non affichés. `carte efface` : `{ efface: true, places: 0, points: [] }`.
`x`, `y` : coordonnées de carte du jeu (1 décimale), `null` si inconnues. `nature` (points de chasse seulement, `null` ailleurs) :
`possible` (point d’apparition ou départ d’ALÉA, jamais la position réelle) ou `observé` (relevé communautaire Allagan Tools). `ffxiv-guide chasse` envoie `carte chasse`.
Côté plugin, `chasse` seul répond `{ billets: [{ nom, recompenses, monnaie, marchands, cibles: [{ nom, zone, tues, requis, alea, points, recompenses, monnaie, marchands }] }], carte }`.
`recompenses` = `{ experience, gils, quantiteMonnaie }` (feuille MobHuntReward ; `null` si la feuille n’en donne pas ; au niveau du billet : somme des cibles).
`monnaie` = `{ id, nom }` de la monnaie de chasse (insigne allié 27, Centurio 10307, de chasse 26533 ; table par palier de la feuille, nom lu en français) ou `null` ;
au niveau du billet, `null` si les cibles n’ont pas toutes la même. `marchands` = `[{ pnj, zone, x, y, etherite }]` (au plus 8 PNJ dont une boutique accepte cette monnaie ; les boutiques ouvertes par un dialogue spécial ne sont pas listées).

## `vol`

Sans zone : `{ regions: [{ zone, territoire, extension, volDebloque, ventsObtenus, ventsTotal, quetesFaites, quetesTotal }] }`
(toutes les régions, y compris celles déjà débloquées). Avec une zone ou `ici` :
`{ zone, territoire, extension, volDebloque, vents: [{ nom, obtenu, x, y, quete }] }` ; `quete` est l’id de la quête
de vol (ses coordonnées sont celles du PNJ de départ), `null` pour un vent du terrain.

## `quete NOM|ID` (fiche unique)

`{ id, nom, etat, niveau, extension, depart: { pnj, zone, x, y, etherite } | null, prerequis: [{ id, nom, etat }],
alternatives: [[{ id, nom, etat }]], objets: [{ id, nom, quantite, possede }], objectifs, blocages, aVerifier,
recompenses, suite, … }`. Pas de `data` quand plusieurs quêtes correspondent. Champs ajoutés :

| Champ | Contenu |
| --- | --- |
| `type` | `principale`, `job`, `rôle`, `classe`, `compagnie`, `saisonnière`, `tribale`, `bleue` ou `annexe` (icône de quête du client + catégorie du journal). |
| `genre`, `categorie` | Genre et catégorie du journal, en français (`null` si absents). |
| `destination` | `{ pnj, zone, x, y }` du PNJ de fin de quête, `null` si non dérivable. |
| `depart.etheriteSecondaire` | Sous-éthérite (réseau urbain) la plus proche du départ, `null` si aucune. |
| `recompenses` | `[{ id, nom, quantite, optionnel }]` : objets de la feuille Quest. `optionnel` = au choix (liste de choix ou un seul objet selon le job). Inclut la monnaie de récompense. |
| `gils` | Gils de la quête ou `null`. |
| `experienceFacteur` | Facteur d’expérience de la feuille (pas des points d’expérience) ou `null`. |
| `suite`, `suiteTotal` | Quêtes qui ont celle-ci comme prérequis `[{ id, nom, etat }]` (12 au plus) et leur nombre réel. |
| `debloque` | `[{ type, id, nom }]`, `type` : `mission` (id de ContentFinderCondition), `vol`, `job`, `action`, `action générale`, `emote`, `fonction` (récompense « autre » du client), `boutique`. |
| `principaleNonTerminee` | `true` si la quête est de l’épopée et que le personnage ne l’a pas terminée (une donnée inconnue n’est jamais « terminée »). |

## `objet NOM|ID` (fiche unique)

`{ id, nom, inventaire, repartition, sources: [{ type, texte }], vendeurs: [{ pnj, zone, x, y, prix }], quetes: [{ id, nom }] }`.
`type` : vendeur, récolte, pêche, quête, butin, échange, artisanat, marché, autre.

## `journal`

Liste de `{ id, nom, etape, objectifs: [texte], zone }`.

## `zone NOM|ici` (une zone)

`{ zone, territoire, quetes: [{ id, nom, etat, couleur, niveau, x, y }] }` (`couleur` : « bleue » ou « non bleue »).
`zone toutes` n’a pas de `data`.

## `mission NOM|ID` (fiche unique)

`{ id, nom, type, typeId, extension, zone, niveau, niveauObjet, taille: { total, tanks, soigneurs, dps }, renforts, renfortsMode
(« compagnons » | « renforts »), debloque, termine, deblocage: { quete: { id, nom }, pnj, zone, x, y, etherite, autresQuetes } | null,
deblocageRaison, recompenses: { disponible, source, raison, montures, mascottes, orchestrions, equipement: { nombre, niveauObjetMin,
niveauObjetMax, objets }, autres }, roulettes, restrictions: { niveauSynchronise, niveauObjetSynchronise, desyncAutorisee, modeExplorateur, jobs } }`.
Plusieurs correspondances : `ok = false` et `{ correspondances: [{ id, nom, type, niveau }], total }`. La quête de déblocage n'existe dans
les données du jeu que pour une minorité de missions : sinon `deblocage = null` et `deblocageRaison` l'explique.

## `autour [ZONE|ici]`

`{ zone, territoire, extension, region, categories: { quetes: { total, terminees, accessibles, bleuesRestantes, enCours, bloquees,
aConfirmer, ensemble }, vents: { total, obtenus, volDebloque, ensemble } | null, panoramas: { total, vus }, alea: { total, noms,
progression: null }, marques: { b, a, s }, marchands: [{ pnj, x, y, etherite, boutiques }], marchandsTotal, contenus: [{ id, nom,
debloque, lien, quete }] }, provenances, nonSuivi }`. Chaque catégorie a son propre total ; aucun pourcentage ne les mélange.
`marques` compte des points d'apparition possibles (un point peut servir à plusieurs rangs), jamais des positions en direct.

## `chasse --liste`

Les billets sans ouvrir la carte : `{ billets: [{ nom, recompenses, monnaie, marchands, cibles: [{ nom, zone, tues, requis, alea,
recompenses: { experience, gils, quantiteMonnaie }, monnaie: { id, nom }, marchands: [{ pnj, zone, x, y, etherite }],
points: [{ nom, zone, x, y, nature }] }] }], carte: null }`. `nature` : « possible » (point d'apparition) ou « observé » (relevé communautaire).

## `actualites` (calculé par le terminal, sans le plugin)

`{ source, langue, actualise, erreurs, monde: { name, center, status, category, creation } | null, enCours, aVenir, maintenances,
annonces, toutes }` ; chaque annonce : `{ id, type, titre, etat, debut, fin, formeDate, quand, debutDans, finDans, dates, lien, publie,
resume, source }`. `dates` est la phrase officielle d'où viennent les dates ; sans elle, `debut` et `fin` valent `null` (rien n'est estimé).

## `objet` — champs ajoutés en 2.0

`rarete`, `rareteLibelle`, `categorie`, `niveauRequis`, `niveauObjet`, `jobs`, `stats: [{ nom, valeur, valeurHq }]`,
`materia: { emplacements, superieure } | null`, `commerce: { vendableHdv, echangeable, vendablePnj, prixPnj, achetablePnj, prixAchatPnj }`,
`utilisations: [{ recette, resultat: { id, nom }, metier, niveau }]` + `utilisationsTotal`, `echanges: [{ boutique, pnj, zone, x, y,
etherite, cout: [{ id, nom, quantite, possede }], manque: [{ id, nom, quantite }], assez, quantite, saisonnier, queteRequise }]` +
`echangesTotal`, `ameliorations: [{ resultat: { id, nom, niveauObjet }, cout, manque, assez, boutique, pnj, zone, x, y, etherite,
saisonnier }]` + `ameliorationsTotal`. `possede` et `assez` valent `null` quand le portefeuille n'est pas lu.

## `equipement`

`{ niveauObjetMoyen, niveauObjetJeu, regle, fiabilite, emplacementsVides, pieces: [{ emplacement, slot, id, nom, niveauObjet, hq,
materias, materiasDetail, emplacementsLibres, emplacementsTotal, surchargePossible, etat, lienSpirituel, ameliorations,
ameliorationsTotal }] }`. Moyenne : somme des 12 emplacements ÷ 12 (cristal d'âme exclu, arme à deux mains comptée deux fois).

## `monnaie NOM|ID`

`{ id, nom, possede, plafond, limiteHebdo, utiliseHebdo, marchands: [{ pnj, zone, x, y, etherite, boutique, saisonnier }],
marchandsTotal, boutiquesNonLocalisees, echanges: [{ objet: { id, nom, niveauObjet }, prix, quantite, assez }], echangesTotal,
sources: [{ type, texte }] }`.

## `liste` (terminal, sans le plugin)

`{ objets: [{ id, nom, voulu }] }` — liste locale d'objets recherchés (`liste ajoute ID [QUANTITÉ] [NOM]`, `liste retire ID`, `liste vide`).

## `perf` (mesure en jeu)

`perf --debut` démarre l'enregistrement du temps de chaque image (2 min au plus) ; `perf` l'arrête et renvoie
`{ images: { images, secondes, fpsMoyen, fps1PourCentBas, imageMaxMs, imageMoyenneMs } | null, fenetreSecondes,
commandes: [{ mode, filDuJeuMs, pauseMaxMs, totalMs }], memoire: { processusMo, tasNetMo } }`. `pauseMaxMs` est la plus longue
occupation d'un seul coup du fil du jeu ; `processusMo` couvre tout le jeu (Dalamud et tous les plugins compris).

## `evenements` — ajout 2.0

`data` est inchangé (fêtes du jeu et leurs quêtes). Le terminal ajoute à la réponse une clé `officiels` :
`[{ id, titre, quand, lien, fin, dates, source: "Lodestone" }]`, les événements officiels en cours lus dans la copie locale
du Lodestone (aucun téléchargement par `evenements` ; `actualites` met la copie à jour). Quand le jeu n'expose pas ses fêtes
dans la zone actuelle, la dernière lecture (48 h au plus) est reprise et sa date est donnée.

## `collection` — filtres 2.0

`--solo` (sources faisables seul : achat en gils, quête, tableau des ventes, pêche, récolte) et `--obtenus` (ce qui est déjà
obtenu). Chaque élément de `manquants` gagne `solo` et `obtenu`.

## `nettoyage` (simulation, jamais de vente)

`{ simulation: true, vendre, verifier, marche, proteges, totaux: { placesLiberees, gilsPnj, placesAVerifier, gilsAVerifier },
regles: { "faible-valeur", doublons, obsoletes, "garder-valeur" }, garder, listeVendre, seuilGarder, modeAutomatique: false,
setsLus, prix, historique: [] }`. Chaque objet : `{ id, nom, hq, quantite, places, emplacements, motif, gilsPnj, gilsMarche }`.
Protections absolues (avant toute règle) : porté, set d'équipement (tout l'équipement si les sets ne sont pas lus), liste
« garder », objet de collection non appris ou état non lu, teinture, unique, rareté élevée, protégé par le jeu, sans prix PNJ,
valeur au marché inconnue. Doublons et équipement ancien vont dans `verifier` (glamour), jamais dans `vendre`.
Réglages : `nettoyage regle NOM oui|non`, `nettoyage garder|vendre|retirer ID`, `nettoyage seuil GILS` (fichier
`nettoyage/<personnage>.json` dans le dossier du plugin). `nettoyage auto` est refusé : le plugin ne vend jamais (restrictions
Dalamud : aucune interaction automatique avec les serveurs du jeu).

Règle `meilleur-ilvl` (par défaut) : pour chaque classe et chaque emplacement (deux bagues), seule la pièce au plus haut niveau
d'objet est gardée ; l'équipement porté et celui des sets y participent et restent protégés. Tout autre équipement est proposé
(sceaux de grande compagnie s'il est vert ou bleu), avec la pièce qui le remplace dans le motif. Le joueur vérifie avant de vendre.
