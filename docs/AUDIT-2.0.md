# Audit fonctionnel — vers Guide FFXIV Terminal 2.0 (28 nov. 2026)

État réel vérifié dans le code et par les tests (pas d'après le nom des commandes).
Légende : ✅ complète · 🟡 fonctionnelle mais sous-exploitée · 🔍 présente mais difficile d'accès ·
🧩 partielle · ➕ absente alors que les données existent · ⛔ impossible de manière fiable aujourd'hui.

## 1. Fonctionnalités existantes

| Domaine | Commande(s) | État | Constat |
| --- | --- | --- | --- |
| Quêtes | `quete`, `suite`, `zone`, `journal` | 🟡 | Prérequis, alternatives, blocages, départ et objets demandés présents en JSON depuis le 28/11. Manquent : PNJ de destination, éthérite secondaire, quêtes suivantes (`suite` vide), contenus débloqués par la quête, récompenses (absentes du texte). |
| Vol | `vol`, `carte vents` | ✅ | JSON par région et par zone ; vue par extension dans le cockpit. |
| Exploration | `exploration` | 🟡 | Panoramas avec heures, émote, météo « estimée » (colonne non documentée). |
| Activités | `quotidien`, `hebdo`, `priorites`, `reset`, `activite` | 🟡 | Checklist riche. Le snapshot lit aussi le **livre de Khloé (vignettes, secondes chances)**, les **mandats**, les **livraisons spéciales**, le **minuteur des cartes au trésor**, les **servants**, l'**escadron**, le statut **mentor** et le **niveau d'objet moyen** : jamais montrés à l'accueil. |
| Chasse | `chasse`, `carte chasse` | 🟡 | Cibles, kills, points (B/A/S chargés mais seul B utilisé). Pas de récompenses des billets, ni de monnaies, ni de marchands. |
| Contenus | `contenus`, `endgame`, `farm`, `butin`, `objectif` | 🧩 | Listes par type ; pas de **fiche de mission** (taille de groupe, renforts PNJ, quête de déblocage, récompenses regroupées). Données disponibles : `ContentFinderCondition`, `ContentMemberType`, `DawnContent`, butin Allagan Tools. |
| Objets | `objet`, `inventaire` | 🧩 | Sources et inventaires. Manquent : rareté, catégorie, niveau, **statistiques**, **matérias**, conditions (jobs, niveau), **utilisations** (recettes qui l'emploient), **coûts d'échange** et **améliorations** (SpecialShop). |
| Équipement | — | ➕ | Équipement porté lu par le plugin (`EquippedItems`) mais aucune vue. |
| Économie | `vente`, `transfo`, `prix`, `liquidite`, `arbitrage`, `investissement`, `vendeur`, `economie`, `gils`, `monnaies`, `farm gils` | 🟡 | Moteur riche ; pas de liste d'objets recherchés ni de « coût d'un panier ». |
| Monnaies | `monnaies`, `economie` | 🧩 | Soldes et plafonds ; pas de **fiche monnaie** (sources, marchands avec coordonnées, catalogue d'échange, « assez pour… »). L'index d'échanges existe déjà (`ExchangeIndex`). |
| Collections | `collection`, `hauts-faits`, `mirage`, `triple-triade`, `mage-bleu`, `peche` | 🟡 | Bien couvert ; filtres « solo / débloqué » absents ; titres et cadres de portrait non suivis. |
| Personnage | `perso`, `allies`, `compagnie`, `chocobo`, `compagnons` | 🟡 | Profil non mis en scène (accueil). |
| Contenus spéciaux | `eureka`, `bozja`, `croissant`, `ile`, `cosmique` | 🧩 | Lisibles seulement dans la zone (cache daté). |
| Actualités | `actualites` | ✅ (28/11) | Flux officiels Lodestone, état des mondes, rappels. |
| Suivi | `historique`, `progression`, `suivi`, `alertes`, `ff14 --veille` | 🟡 | Objectifs non visibles comme « reprendre ». |
| Recherche | Ctrl+K | 🟡 | 115 737 noms en 4 langues après `cache construire` ; pas de groupement par catégorie ni de PNJ/marchands/recettes en résultats ouvrables. |
| Claude | questions libres | 🟡 | Lecture seule ; réponses sans actions cliquables ; erreurs de quota non distinguées. |
| Marqueurs | `carte …`, ✕ global, F8 | ✅ | Confirmation par le plugin ; le nombre de points posés est vérifié. Le plugin **ne peut pas lister** les marqueurs actifs (il ne garde que les derniers posés) : 🧩. |

## 2. Données récupérées mais jamais utilisées dans l'interface

* Snapshot d'activités : `AverageItemLevel`, `WondrousTails*`, `LeveAllowances`, `CustomDeliveryAllowances`, `NextMapAllowance`,
  `Retainers` (fins d'entreprise), `SquadronMembers`, `FrontlineWeeklyMatches`, `IsMentor`.
* `HuntSpawns` : points A et S (seul le rang B sert).
* Feuilles chargées par Lumina mais non exploitées : `BaseParam`/`ItemLevel` (statistiques), `Materia`, `ContentMemberType` (taille de groupe),
  `DawnContent` (renforts), `Fate` (ALÉA par zone), `GatheringItem`/`GatheringPoint` (horaires), `SpecialShop` côté **coûts d'amélioration**.

## 3. Impossible de manière fiable (à ne pas promettre)

* Position réelle d'une marque de chasse (seuls les points d'apparition possibles sont connus).
* Liste des marqueurs posés par d'autres outils ou par le joueur.
* Fenêtres météo de pêche/récolte « exactes » sans table communautaire (le client ne les décrit pas toutes).
* Mécaniques de boss : aucune source fiable dans le client ; une fiche de préparation ne peut venir que d'un texte saisi/cité.
* Dates de fin d'événements absentes du Lodestone (« fin non annoncée »).

## 4. Opportunités supplémentaires (au-delà de la demande)

Classées par utilité (U), faisabilité (F), fiabilité (R) et coût de maintenance (M) — 5 = meilleur, M 5 = peu coûteux.

| # | Idée | U | F | R | M | Décision |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | **Fiche « Ce qu'il me manque »** sur tout objet échangeable : coût, monnaies/composants possédés, manquants, et où les obtenir (liens) | 5 | 4 | 5 | 4 | ✅ phase 3 |
| 2 | **Autour de moi** : quêtes, vents, panoramas, ALÉA, marques B/A/S, marchands de la zone actuelle, en une page | 5 | 4 | 4 | 4 | ✅ phase 4 |
| 3 | **Accueil configurable** (modules, ordre, détail) + carte « Reprendre » (dernière fiche) | 5 | 5 | 5 | 5 | ✅ phase 2 |
| 4 | **Bilan de zone par catégorie** (quêtes, vents, panoramas, ALÉA, marques) avec des pourcentages séparés et définis | 5 | 4 | 4 | 4 | ✅ phase 4 |
| 5 | **Équipement porté** : iLvl par pièce, matérias, emplacements libres, améliorations possibles et leur coût | 4 | 4 | 4 | 3 | ✅ phase 4 |
| 6 | **Fiche de mission** : taille, renforts PNJ, déblocage (quête + PNJ), récompenses notables | 4 | 4 | 4 | 4 | ✅ phase 4 |
| 7 | **Actions dans les réponses de Claude** : chaque commande citée devient un lien ; réponse marquée « IA, non vérifiée » | 4 | 5 | 5 | 5 | ✅ phase 6 |
| 8 | **Mode anti-spoiler** : masquer noms/résumés de quêtes principales non terminées | 4 | 4 | 4 | 4 | ✅ phase 6 |
| 9 | **Panier d'objets** : liste personnelle d'objets recherchés avec coût total estimé et alertes de prix facultatives | 4 | 3 | 4 | 3 | 🧩 plus tard (alertes réseau) |
| 10 | **Minuteurs du jeu à l'accueil** : servants, carte au trésor, escadron, livre de Khloé (données déjà lues) | 5 | 5 | 5 | 5 | ✅ phase 2 |
| 11 | **Mode ASCII** pour terminaux sans glyphes | 3 | 5 | 5 | 5 | ✅ phase 6 |
| 12 | **Panneaux épinglés** : garder une fiche ouverte à droite pendant la navigation (comparaison) | 4 | 3 | 5 | 3 | 🧩 évalué |
