"""Guide commands and discoverable cockpit views. Requests keep their existing wire format."""

from __future__ import annotations

import unicodedata
from dataclasses import dataclass

try:
    from . import i18n
except ImportError:  # run as a script (tui.py)
    import i18n

_ = i18n._


GROUPS = (
    "Activités", "Quêtes", "Combat", "Économie", "Collections", "Personnage",
    "Contenus spéciaux", "Suivi", "Paramètres",
)
UI_COMMANDS = (
    ("/accueil", "Tableau de bord"), ("/aide", "Aide et commandes"),
    ("/historique", "Historique du terminal"), ("/favoris", "Favoris de commandes"),
    ("/clear", "Effacer l’historique"), ("/ia on", "Activer Claude"),
    ("/ia off", "Désactiver Claude"), ("/quit", "Quitter ff14"),
)
OBJECTIVES = ("gils", "equipement", "pgs", "experience", "montures", "completion", "deblocages")
MAP_TARGETS = ("quete", "objet", "vents", "chasse", "zone", "efface")


def normalize(text: str) -> str:
    text = unicodedata.normalize("NFKD", text.casefold())
    return "".join(char for char in text if not unicodedata.combining(char))


@dataclass(frozen=True)
class Option:
    key: str
    label_fr: str  # French source text; `label` is the text in the current language
    value: str = ""
    alias: str = ""
    dest: str = ""
    constant: str = ""
    group: str = ""
    default: int | None = None
    choices: tuple[str, ...] = ()

    @property
    def label(self) -> str:
        return _(self.label_fr)

    @property
    def flag(self) -> str:
        return "--" + self.key


@dataclass(frozen=True)
class Command:
    name: str
    category_fr: str  # French source texts; category, group, label, help and query are read in the current language
    group_fr: str
    label_fr: str
    help_fr: str
    kind: str = "core"
    query_fr: str = ""
    required: bool = False
    options: tuple[Option, ...] = ()
    fixed_choice: tuple[str, ...] = ()

    @property
    def category(self) -> str:
        return _(self.category_fr)

    @property
    def group(self) -> str:
        return _(self.group_fr)

    @property
    def label(self) -> str:
        return _(self.label_fr)

    @property
    def help(self) -> str:
        return _(self.help_fr)

    @property
    def query(self) -> str:
        return _(self.query_fr) if self.query_fr else ""

    @property
    def usage(self) -> str:
        parts = [self.name]
        if self.fixed_choice:
            parts.append("{" + "|".join(self.fixed_choice) + "}")
        if self.query:
            parts.append(self.query if self.required else f"[{self.query}]")
        parts.extend(f"[{opt.flag}{' ' + opt.value if opt.value else ''}]" for opt in self.options)
        return " ".join(parts)


def core(name, category, group, label, help_text, query="", *, required=False, options=(), fixed_choice=()):
    return Command(name, category, group, label, help_text, "core", query, required, options, fixed_choice)


def module(name, category, group, label, help_text, query="TEXTE", *, required=False, options=()):
    return Command(name, category, group, label, help_text, "module", query, required, options)


MISSING = Option("manquants", "Seulement les éléments manquants")
HQ = Option("hq", "Haute qualité")
ON_MAP = Option("carte", "Ouvrir la carte du jeu")
COMMANDS = {command.name: command for command in (
    core("priorites", "Activités", "Échéances", "Priorités", "Activités à privilégier maintenant",
         options=(Option("objectif", "Objectif", "CHOIX", choices=OBJECTIVES),)),
    core("quotidien", "Activités", "Échéances", "Quotidiennes", "État des activités quotidiennes"),
    core("hebdo", "Activités", "Échéances", "Hebdomadaires", "Khloé, livraisons, mémoquartz et autres activités"),
    core("reset", "Activités", "Échéances", "Remises à zéro", "Prochaines remises à zéro à l’heure locale"),
    core("farm", "Activités", "Répétables", "Farm illimité", "Contenus sans remise à zéro"),
    module("farmdonjon", "Activités", "Répétables", "Farm de donjon",
           "Farme l’équipement d’un donjon (ex. Château de Doma) pour la livraison experte : ouvre la mission, compte les sceaux obtenus. farm DONJON · farm stop · farm etat",
           "DONJON OU stop"),
    core("activite", "Activités", "Répétables", "Fiche activité", "Consulter ou noter une activité", "NOM", required=True,
         options=(Option("fait", "Noter faite", dest="note", constant="fait", group="note"),
                  Option("annule", "Retirer les notes", dest="note", constant="annule", group="note"),
                  Option("plus-un", "Ajouter une tentative", dest="note", constant="+1", group="note"))),
    core("journal", "Quêtes", "Journal et recherche", "Journal", "Quêtes actuellement acceptées"),
    core("quete", "Quêtes", "Journal et recherche", "Fiche quête", "État, lieu et prérequis d’une quête", "NOM OU ID", required=True),
    core("suite", "Quêtes", "Journal et recherche", "Séries de quêtes", "Progression d’une suite ou catégorie", "NOM", required=True),
    core("zone", "Quêtes", "Zones et vol", "Quêtes par zone", "Quêtes restantes et progression par zone ou éthérite", "ZONE",
         options=(Option("bleues", "Déblocages", dest="couleur", constant="bleue", group="couleur"),
                  Option("rouges", "Prérequis manquants", dest="couleur", constant="rouge", group="couleur"),
                  Option("etherite", "Filtrer par éthérite", "NOM", alias="--éthérite"))),
    core("vol", "Quêtes", "Zones et vol", "Vents éthérés", "Vol débloqué, vents et quêtes manquantes", "ZONE"),
    core("carte", "Quêtes", "Marqueurs", "Carte du jeu", "Pose ou retire les marqueurs de Guide FFXIV", "NOM", fixed_choice=MAP_TARGETS),
    core("chasse", "Combat", "Chasse et butin", "Cibles de chasse", "Ouvre la carte du jeu sur les cibles restantes",
         options=(Option("liste", "Liste des contrats (récompenses, monnaie, marchands) sans ouvrir la carte"),)),
    core("butin", "Combat", "Chasse et butin", "Butin de mission", "Objets par boss et disponibilité en désynchronisé", "BOSS OU MISSION",
         required=True, options=(Option("mission", "Mission précise", "NOM"),)),
    core("endgame", "Combat", "Missions et armes", "Fin de jeu", "Contenus de fin de jeu débloqués et terminés"),
    core("contenus", "Combat", "Missions et armes", "Contenus à débloquer", "Missions avec les conditions et lieux connus", "TYPE"),
    module("reliques", "Combat", "Missions et armes", "Reliques", "Progression des armes et étapes restantes", "JOB OU SÉRIE"),
    module("nettoyage", "Économie", "Vendre", "Nettoyage d’inventaire",
           "Simulation : quoi vendre au PNJ, quoi garder, places libérées et gils (rien n’est vendu)", "ACTION"),
    module("equipement", "Personnage", "Profil et inventaire", "Équipement porté",
           "Niveau d’objet par pièce, matérias, emplacements libres et améliorations possibles", ""),
    module("monnaie", "Économie", "Soldes et conversions", "Fiche monnaie",
           "Solde, plafond, marchands et objets échangeables contre une monnaie", "NOM OU ID", required=True),
    module("mission", "Combat", "Missions et armes", "Fiche de mission",
           "Taille du groupe, renforts, déblocage, récompenses, roulettes et restrictions d’une mission", "NOM OU ID", required=True),
    module("autour", "Quêtes", "Zones et vol", "Autour de moi",
           "Ce qu’il reste dans une zone : quêtes, vents, panoramas, ALÉA, marques, marchands, contenus", "ZONE OU ici"),
    core("gils", "Économie", "Soldes et conversions", "Gils", "Solde et pistes garanties, marché ou hasard"),
    core("monnaies", "Économie", "Soldes et conversions", "Monnaies", "Monnaies et plafonds", "toutes"),
    core("economie", "Économie", "Soldes et conversions", "Conversions", "Conversions, gains nets et objectif financier",
         options=(Option("objectif", "Montant visé", "GILS"),)),
    module("farmgils", "Économie", "Soldes et conversions", "Farm de gils", "Méthodes de gils filtrées. Alias : farm gils",
           options=(Option("sans-craft", "Sans artisanat"), Option("solo", "Solo"), Option("sans-luck", "Sans hasard"),
                    Option("desync", "Désynchronisé"))),
    core("vente", "Économie", "Vendre", "À vendre", "Objets de l’inventaire rentables sur Universalis",
         options=(Option("min", "Gain minimal sur le PNJ", "GILS", dest="minimum", default=2000),)),
    module("ventes", "Économie", "Vendre", "Annonces des servants", "Objets en vente et concurrence", "SERVANT"),
    core("transfo", "Économie", "Vendre", "Transformations", "Produits rentables et difficulté de fabrication", "OBJET"),
    module("prix", "Économie", "Marché", "Prix par monde", "Relevés Universalis par monde", "OBJET", required=True, options=(HQ,)),
    module("liquidite", "Économie", "Marché", "Liquidité", "Fréquence et stabilité des ventes", "OBJET", required=True, options=(HQ,)),
    module("vendeur", "Économie", "Marché", "Vendeurs PNJ", "Prix et points de vente chez les PNJ", "OBJET", required=True),
    module("arbitrage", "Économie", "Marché", "Arbitrage", "Objets à acheter ailleurs pour revendre sur son monde",
           options=(Option("budget", "Budget", "GILS"), Option("marge", "Marge minimale", "GILS"))),
    module("investissement", "Économie", "Marché", "Investissement", "Objets à revendre selon un budget", "BUDGET", required=True),
    module("collection", "Collections", "Catalogues", "Collections", "Montures, mascottes, tenues, emotes et autres collections", "TYPE OU NOM",
           options=(MISSING, Option("sans-chance", "Sans hasard"), Option("facile", "Faciles"), Option("solo", "Faisables seul"),
                    Option("obtenus", "Déjà obtenus"))),
    module("hauts-faits", "Collections", "Catalogues", "Hauts faits", "Progression, objectifs proches et récompenses", "FILTRE",
           options=(Option("proches", "Proches de la fin"), Option("recompenses", "Avec récompenses"))),
    module("mirage", "Collections", "Catalogues", "Mirages", "Prisme, bahut, planches et apparences", "NOM OU bahut", options=(MISSING,)),
    module("triple-triade", "Collections", "Catalogues", "Triple Triade", "Cartes, adversaires et tournois", "NOM", options=(MISSING,)),
    module("exploration", "Collections", "Carnets", "Panoramas", "Carnet d’exploration", "ZONE OU EXTENSION", options=(MISSING, ON_MAP)),
    module("peche", "Collections", "Carnets", "Pêche", "Poissons, points et conditions de pêche", "POISSON OU ZONE", options=(MISSING, ON_MAP)),
    module("mage-bleu", "Collections", "Carnets", "Mage bleu", "Sorts appris, manquants et sources", "SORT", options=(MISSING,)),
    core("perso", "Personnage", "Profil et inventaire", "Profil et jobs", "Job, zone, niveaux et progression du personnage"),
    core("objet", "Personnage", "Profil et inventaire", "Fiche objet", "Inventaire et sources d’obtention d’un objet", "NOM OU ID", required=True),
    module("inventaire", "Personnage", "Profil et inventaire", "Inventaire et servants", "Objets dans les espaces lus, dont les servants ouverts", "OBJET"),
    module("allies", "Personnage", "Réputation et compagnons", "Peuples alliés", "Rangs, réputation, quêtes et vendeurs", "PEUPLE"),
    module("compagnie", "Personnage", "Réputation et compagnons", "Grande Compagnie", "Grade, promotion, sceaux et escadron"),
    module("chocobo", "Personnage", "Réputation et compagnons", "Chocobo", "Niveau, compétences et bardes"),
    module("compagnons", "Personnage", "Réputation et compagnons", "Compagnons de mission", "Compagnons et alliés de l’Écho", "MISSION"),
    module("eureka", "Contenus spéciaux", "Explorations", "Eurêka", "Niveau élémentaire, zones, monnaies et reliques"),
    module("bozja", "Contenus spéciaux", "Explorations", "Bozja", "Résistance, actions oubliées et monnaies"),
    module("croissant", "Contenus spéciaux", "Explorations", "Croissant occulté", "Progression, jobs fantômes et monnaies"),
    module("ile", "Contenus spéciaux", "Explorations", "Île de félicité", "Rang, ressources et déblocages"),
    module("cosmique", "Contenus spéciaux", "Explorations", "Exploration cosmique", "Progression, missions et monnaies"),
    module("evenements", "Contenus spéciaux", "Événements et logement", "Événements", "Événements saisonniers et collaborations"),
    module("logement", "Contenus spéciaux", "Événements et logement", "Logement", "Loterie, prix et conditions", "QUARTIER"),
    core("objectif", "Contenus spéciaux", "Événements et logement", "Recherche de déblocage", "Accéder à un contenu ou obtenir une récompense", "NOM", required=True),
    module("historique", "Suivi", "Progression", "Relevés du personnage", "Relevés de progression enregistrés"),
    module("progression", "Suivi", "Progression", "Bilan de progression", "Changements depuis un relevé", "PÉRIODE"),
    module("suivi", "Suivi", "Objectifs et alertes", "Objectifs suivis", "Voir ou modifier les objectifs persistants", "ACTION"),
    module("alertes", "Suivi", "Objectifs et alertes", "Alertes du moment", "Servants, plafonds et remises à zéro"),
    module("cache", "Paramètres", "Maintenance", "Cache statique", "Construire, actualiser, reconstruire ou annuler le cache", "ACTION"),
    Command("actualites", "Activités", "Échéances", "Actualités FFXIV",
            "Événements, maintenances, lettres du producteur et annonces du Lodestone officiel", "local",
            options=(Option("forcer", "Télécharger maintenant"),)),
    module("perf", "Paramètres", "Maintenance", "Performances en jeu",
           "Mesure FPS, temps pris au fil du jeu par chaque commande et mémoire (perf --debut, puis perf)", "",
           options=(Option("debut", "Démarrer la mesure"),)),
    Command("gainfarm", "Économie", "Gagner des gils", "Suivi du farm",
            "Suit les gils gagnés pendant un farm (demarre, arrete) ; affiché sur la page Farm de gils", "local", "ACTION"),
    Command("liste", "Économie", "Vendre", "Objets recherchés",
            "Ta liste d’objets recherchés (ajoute, retire, vide), avec la quantité voulue", "local", "ACTION"),
    Command("diagnostic", "Paramètres", "Maintenance", "Diagnostic", "Vérifie le plugin et la disponibilité des sources", "local"),
    Command("version", "Paramètres", "Maintenance", "Versions", "Versions du terminal, du plugin et du jeu", "local"),
)}


@dataclass(frozen=True)
class View:
    argv: tuple[str, ...]
    label_fr: str
    group_fr: str = ""
    form: bool = False

    @property
    def label(self) -> str:
        return _(self.label_fr)

    @property
    def group(self) -> str:
        return _(self.group_fr) if self.group_fr else ""

    @property
    def command(self) -> Command:
        return COMMANDS[self.argv[0]]

    @property
    def key(self) -> str:
        return " ".join(self.argv)

    @property
    def category(self) -> str:
        return self.command.category

    @property
    def submenu(self) -> str:
        return self.group or self.command.group

    @property
    def field(self) -> str:
        if self.argv[0] == "carte":
            return {"quete": _("QUÊTE"), "objet": _("OBJET"), "vents": _("ZONE")}.get(self.argv[1], "")
        if self.argv == ("suivi", "ajoute"):
            return _("TYPE ET CIBLE")
        if self.argv == ("suivi", "retire"):
            return _("NUMÉRO")
        return self.command.query if self.form else ""

    @property
    def required(self) -> bool:
        return self.command.required or self.argv in (
            ("carte", "quete"), ("carte", "objet"), ("suivi", "ajoute"), ("suivi", "retire"),
        )

    def build(self, value: str, options: tuple[str, ...] = ()) -> list[str]:
        value = value.strip()
        if self.required and not value:
            raise ValueError(_("Renseigne {champ}.", champ=self.field.lower()))
        return [*self.argv, *([value] if value else []), *options]


def variants(name, rows, group="", *, form=False):
    return tuple(View((name, *args.split()), label, group, form) for args, label in rows)


VIEWS = (
    *(View((cmd.name,), cmd.label_fr, form=cmd.required) for cmd in COMMANDS.values() if cmd.name != "carte"),
    *variants("zone", (("ici", "Zone actuelle"), ("toutes", "Bilan par zone et extension"),
                       ("toutes --bleues", "Quêtes bleues globales"), ("ici --rouges", "Quêtes bloquées ici"))),
    *variants("vol", (("ici", "Vents de la zone actuelle"),)),
    *variants("autour", (("ici", "Autour de moi (zone actuelle)"),)),
    *variants("carte", (("quete", "Marquer une quête"), ("objet", "Marquer un objet"), ("vents", "Marquer les vents")), form=True),
    *variants("carte", (("chasse", "Marquer les cibles de chasse"), ("efface", "Effacer les marqueurs"))),
    *variants("contenus", (("donjons", "Donjons"), ("defis", "Défis"), ("raids", "Raids"))),
    *variants("contenus", (("donjons sans fond", "Donjons sans fond"),), "Missions et armes"),
    *variants("monnaies", (("toutes", "Toutes les monnaies"),)),
    *variants("collection", (("montures", "Montures"), ("mini-familiers", "Mini-familiers"),
                             ("coiffures", "Coiffures"), ("emotes", "Emotes"), ("orchestrions", "Orchestrions"),
                             ("accessoires", "Accessoires"), ("cartes", "Cartes de Triple Triade"),
                             ("lunettes", "Lunettes"), ("bardes", "Bardes de chocobo"),
                             ("souvenirs", "Souvenirs"), ("titres", "Titres"), ("cadres", "Cadres de portrait"),
                             ("fonds", "Fonds de portrait"), ("decorations", "Décorations de portrait")), "Récompenses"),
    *variants("progression", (("aujourd'hui", "Progression du jour"), ("semaine", "Progression de la semaine"), ("mois", "Progression du mois"))),
    *variants("suivi", (("ajoute", "Ajouter un objectif"), ("retire", "Retirer un objectif")), form=True),
    *variants("cache", (("statut", "État du cache"), ("construire", "Construire le cache"), ("actualiser", "Actualiser le cache"),
                        ("reconstruire", "Reconstruire le cache"), ("annuler", "Annuler la construction"))),
)
VIEW_BY_KEY = {view.key: view for view in VIEWS}


def view_for(argv) -> View | None:
    exact = VIEW_BY_KEY.get(" ".join(argv))
    if exact or not argv:
        return exact
    return next((VIEW_BY_KEY[" ".join(argv[:end])] for end in range(len(argv) - 1, 0, -1)
                 if " ".join(argv[:end]) in VIEW_BY_KEY), None)


def match_commands(query: str) -> list[View]:
    terms = normalize(query).split()
    return [view for view in VIEWS if all(term in normalize(
        f"{view.key} {view.label} {view.category} {view.submenu} {view.command.help}"
    ) for term in terms)]


def sensitive(argv: tuple[str, ...] | list[str]) -> str:
    mode, *args = argv
    words = " ".join(args).split()
    first = normalize(words[0]) if words else ""
    if mode in {"peche", "exploration"} and any(word.removeprefix("--") == "carte" for word in words):
        if mode == "peche":
            return _("Ouvre la carte sur les points de pêche correspondants et remplace les marqueurs de Guide FFXIV.")
        return _("Ouvre la carte sur les panoramas manquants correspondants et remplace les marqueurs de Guide FFXIV.")
    if mode in {"carte", "chasse"}:
        return (_("Retire les marqueurs de Guide FFXIV.") if mode == "carte" and first == "efface"
                else _("Ouvre la carte du jeu et remplace les marqueurs de Guide FFXIV."))
    if mode == "cache" and first in {"construire", "actualiser", "reconstruire", "annuler", "stop", "arreter"}:
        return _("Modifie le cache statique local ou sa construction.")
    if mode == "farmdonjon" and first not in {"", "etat", "statut", "status"}:
        if first in {"stop", "arret", "arrete", "arreter", "fin", "off"}:
            return _("Arrête le mode farm : retire le point de départ, la barre d’info et les couleurs du farm.")
        return _("Mémorise ton inventaire, ouvre la fenêtre de mission et règle les cases du jeu (le plugin ne clique jamais sur « S’inscrire »).")
    if mode == "suivi" and first not in {"", "liste", "list"}:
        return _("Modifie les objectifs locaux du personnage.")
    if mode == "activite" and (any(word in {"--fait", "--annule", "--plus-un"} for word in words)
                              or len(words) > 1 and words[-1] in {"fait", "annule", "+1"}):
        return _("Modifie les notes locales de l’activité.")
    return ""


def completions() -> list[str]:
    values = {view.key for view in VIEWS} | {command for command, _text in UI_COMMANDS} | {"farm gils", "farm doma", "farm stop"}
    values.update(f"{cmd.name} {option.flag}" for cmd in COMMANDS.values() for option in cmd.options)
    values.update(f"{cmd.name} {option.flag} {choice}" for cmd in COMMANDS.values()
                  for option in cmd.options for choice in option.choices)
    return sorted(values)


# --------------------------------------------------------------------------- cockpit navigation
# The cockpit shows a short rail of player spaces; each space has a few tabs (views of the registry).
# Everything else stays one search away (Ctrl+K) or appears as an action on a fiche.


@dataclass(frozen=True)
class Space:
    key: str
    glyph: str
    label_fr: str
    tabs: tuple[str, ...]  # view keys, in order

    @property
    def label(self) -> str:
        return _(self.label_fr)


SPACES = (
    Space("accueil", "⌂", "Accueil", ()),
    Space("activites", "✓", "Activités", ("quotidien", "hebdo", "priorites", "reset", "actualites", "evenements", "farm")),
    Space("farm", "⚑", "Farm", ("farmdonjon", "farmgils")),
    Space("quetes", "✦", "Quêtes", ("autour ici", "journal", "zone ici", "zone toutes --bleues", "zone ici --rouges", "vol", "exploration",
                                    "contenus")),
    Space("combat", "⚔", "Combat", ("chasse", "endgame", "contenus donjons", "contenus defis", "contenus raids",
                                    "contenus donjons sans fond", "reliques")),
    Space("economie", "¤", "Économie", ("vente", "nettoyage", "liste", "transfo", "gils", "monnaies", "economie", "arbitrage", "ventes")),
    Space("collections", "◆", "Collections", ("collection", "collection montures", "collection mini-familiers", "collection coiffures",
                                              "collection emotes", "collection orchestrions", "collection titres", "collection cadres",
                                              "triple-triade", "hauts-faits", "mirage")),
    Space("personnage", "☺", "Personnage", ("perso", "equipement", "allies", "compagnie", "chocobo", "compagnons", "inventaire")),
    Space("special", "✧", "Spécial", ("eureka", "bozja", "croissant", "ile", "cosmique", "mage-bleu", "peche", "logement")),
    Space("suivi", "◷", "Suivi", ("suivi", "progression", "historique", "alertes")),
    Space("reglages", "⚙", "Réglages", ("cache statut", "diagnostic", "perf", "version")),
)
SPACE_BY_KEY = {space.key: space for space in SPACES}

# Short tab titles (the view label stays the long, descriptive one used by search and help).
TAB_LABELS = {
    "zone ici": "Zone actuelle", "zone toutes --bleues": "Quêtes bleues", "zone ici --rouges": "Bloquées ici",
    "vol": "Vol", "contenus": "À débloquer", "contenus donjons": "Donjons", "contenus defis": "Défis",
    "contenus raids": "Raids", "contenus donjons sans fond": "Sans fond", "endgame": "Fin de jeu", "chasse": "Chasse",
    "collection": "Vue d’ensemble", "collection montures": "Montures", "collection mini-familiers": "Mini-familiers",
    "collection coiffures": "Coiffures", "collection emotes": "Emotes", "collection orchestrions": "Orchestrions", "collection titres": "Titres", "collection cadres": "Cadres",
    "economie": "Conversions", "farmgils": "Farm de gils", "perf": "Performances", "ventes": "Mes annonces", "vente": "À vendre", "liste": "Ma liste", "nettoyage": "Nettoyage",
    "perso": "Profil", "cache statut": "Cache", "suivi": "Objectifs", "historique": "Relevés",
    "autour ici": "Autour de moi", "evenements": "Fêtes en jeu", "farm": "Farm", "farmdonjon": "Farms (démarrer / en cours)", "reset": "Échéances", "actualites": "Actualités",
}


def tab_label(key: str) -> str:
    view = VIEW_BY_KEY.get(key)
    return _(TAB_LABELS[key]) if key in TAB_LABELS else (view.label if view else key)


def ui_commands() -> tuple[tuple[str, str], ...]:
    """UI_COMMANDS with the descriptions in the current language."""
    return tuple((command, _(text)) for command, text in UI_COMMANDS)


def space_of(argv) -> Space | None:
    """The space whose tab shows this command (exact view first, then the command itself)."""
    key = " ".join(argv)
    for space in SPACES:
        if key in space.tabs:
            return space
    view = view_for(argv)
    if view:
        for space in SPACES:
            if view.key in space.tabs:
                return space
        for space in SPACES:
            if any(VIEW_BY_KEY[tab].argv[0] == view.argv[0] for tab in space.tabs if tab in VIEW_BY_KEY):
                return space
    return None


# Actions offered on a fiche, by kind of thing shown. "{id}" and "{name}" are filled from the fiche.
# label, argv template, kind: "open" (navigates) or "map" (changes the game map) or "note" (local change).
FICHE_ACTIONS = {
    "quete": (("Marquer le départ", ("carte", "quete", "{id}"), "map"),
              ("Série de quêtes", ("suite", "{name}"), "open")),
    "objet": (("Marquer", ("carte", "objet", "{id}"), "map"),
              ("Ajouter à ma liste d’objets recherchés", ("liste", "ajoute", "{id}", "1", "{name}"), "note"),
              ("Prix par monde", ("prix", "{id}"), "open"),
              ("Liquidité", ("liquidite", "{id}"), "open"),
              ("Vendeurs PNJ", ("vendeur", "{id}"), "open"),
              ("Dans mes inventaires", ("inventaire", "{id}"), "open"),
              ("Transformer", ("transfo", "{id}"), "open")),
    "activite": (("Noter faite", ("activite", "{id}", "--fait"), "note"),
                 ("+1 tentative", ("activite", "{id}", "--plus-un"), "note"),
                 ("Retirer la note", ("activite", "{id}", "--annule"), "note"),
                 ("Fiche", ("activite", "{id}"), "open")),
    "zone": (("Marquer les vents", ("carte", "vents", "{name}"), "map"),
             ("Vents et quêtes de vol", ("vol", "{name}"), "open"),
             ("Quêtes de la zone", ("zone", "{name}"), "open"),
             ("Panoramas", ("exploration", "{name}"), "open")),
}


def fiche_actions(kind: str, identifier: str = "", name: str = "") -> list[tuple[str, tuple[str, ...], str]]:
    """Concrete actions for one thing; templates needing a missing value are skipped."""
    result = []
    for label, template, action_kind in FICHE_ACTIONS.get(kind, ()):
        label = _(label)
        if ("{id}" in template and not identifier) or ("{name}" in template and not name):
            continue
        argv = tuple(part.replace("{id}", identifier).replace("{name}", name) for part in template)
        if argv[0] in COMMANDS:
            result.append((label, argv, action_kind))
    return result


_ACTIVITY_EFFECTS = {"--fait", "--plus-un", "--annule", "fait", "annule", "plus-un"}


def reload_argv(argv) -> tuple:
    """La version LECTURE d'une commande : ce qu'une relecture (F5, minuteur, rechargement après une action) peut relancer
    sans rien refaire. Une commande à effet (démarrer un farm, reconstruire le cache, noter une activité, vider la liste…)
    n'est JAMAIS rejouée : on relit seulement son état. Bug du 30/11 : `farmdonjon doma` relancé toutes les 10 s."""
    argv = tuple(argv)
    if not argv:
        return argv
    mode, args = argv[0], argv[1:]
    first = normalize(args[0]) if args else ""
    if mode == "farmdonjon" and args and first not in {"etat", "statut", "status"}:
        return ("farmdonjon", "etat")
    if mode == "cache" and first in {"reconstruire", "construire", "efface", "vider"}:
        return ("cache", "statut")
    if mode == "nettoyage" and args:
        return ("nettoyage",)
    if mode == "activite" and any(normalize(arg) in _ACTIVITY_EFFECTS for arg in args):
        return ("activite",) + tuple(arg for arg in args if normalize(arg) not in _ACTIVITY_EFFECTS)
    if mode == "liste" and first in {"vide", "vider", "ajoute", "ajouter", "retire", "retirer", "+", "-"}:
        return ("liste",)
    if mode == "suivi" and first in {"retire", "retirer", "supprime", "remove", "-", "ajoute", "ajouter", "+"}:
        return ("suivi",)
    if mode == "gainfarm":
        return ("farmgils",)
    return argv


def is_effect(argv) -> bool:
    """Vrai pour une commande qui change quelque chose (jeu, plugin ou fichiers locaux) : jamais relancée toute seule."""
    argv = tuple(argv)
    if not argv:
        return False
    first = normalize(argv[1]) if len(argv) > 1 else ""
    return reload_argv(argv) != argv or (argv[0] == "carte" and first in {"efface", "effacer"})


def needs_confirmation(argv) -> str:
    """Only destructive or hard-to-undo actions ask first; explicit marker buttons do not."""
    mode, *args = argv
    first = normalize(args[0]) if args else ""
    if mode == "cache" and first == "reconstruire":
        return _("Efface puis reconstruit tout le cache statique (quelques minutes en arrière-plan).")
    if mode == "suivi" and first in {"retire", "retirer", "supprime", "remove", "-"}:
        return _("Retire définitivement cet objectif.")
    if mode == "activite" and ("--annule" in args or (args and args[-1] == "annule")):
        return _("Retire la note manuelle de cette activité pour la période en cours.")
    if mode == "liste" and first in {"vide", "vider"}:
        return _("Vide toute ta liste d’objets suivis.")
    if mode == "gainfarm" and first in {"arrete", "stop"}:
        return _("Arrête le suivi des gains en cours (le total affiché repart de zéro au prochain départ).")
    return ""
