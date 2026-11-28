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

`{ titre, places, points: [{ nom, zone, x, y }], ailleurs: [{ nom, zone, x, y }], efface }`. `places` est le nombre
de points réellement envoyés à la carte du jeu ; il est égal à `points.length` et au nombre annoncé dans la première
ligne. `ailleurs` liste les points d’autres cartes, non affichés. `carte efface` : `{ efface: true, places: 0, points: [] }`.
`x`, `y` : coordonnées de carte du jeu (1 décimale), `null` si inconnues. `ffxiv-guide chasse` envoie `carte chasse`.
Côté plugin, `chasse` seul répond `{ billets: [{ nom, cibles: [{ nom, zone, tues, requis, alea, points }] }], carte }`.

## `vol`

Sans zone : `{ regions: [{ zone, territoire, extension, volDebloque, ventsObtenus, ventsTotal, quetesFaites, quetesTotal }] }`
(toutes les régions, y compris celles déjà débloquées). Avec une zone ou `ici` :
`{ zone, territoire, extension, volDebloque, vents: [{ nom, obtenu, x, y, quete }] }` ; `quete` est l’id de la quête
de vol (ses coordonnées sont celles du PNJ de départ), `null` pour un vent du terrain.

## `quete NOM|ID` (fiche unique)

`{ id, nom, etat, niveau, extension, depart: { pnj, zone, x, y, etherite } | null, prerequis: [{ id, nom, etat }],
alternatives: [[{ id, nom, etat }]], objets: [{ id, nom, quantite, possede }], objectifs, blocages, aVerifier,
recompenses, suite }`. Pas de `data` quand plusieurs quêtes correspondent.

## `objet NOM|ID` (fiche unique)

`{ id, nom, inventaire, repartition, sources: [{ type, texte }], vendeurs: [{ pnj, zone, x, y, prix }], quetes: [{ id, nom }] }`.
`type` : vendeur, récolte, pêche, quête, butin, échange, artisanat, marché, autre.

## `journal`

Liste de `{ id, nom, etape, objectifs: [texte], zone }`.

## `zone NOM|ici` (une zone)

`{ zone, territoire, quetes: [{ id, nom, etat, couleur, niveau, x, y }] }` (`couleur` : « bleue » ou « non bleue »).
`zone toutes` n’a pas de `data`.
