"""Personal list of wanted items (`ffxiv-guide liste`): stored on this PC only, shared by every character.

What each character owns is never stored here: the cockpit reads it live from the item fiche.
"""

from __future__ import annotations

import json

try:
    from . import i18n, paths
except ImportError:  # run as a plain script
    import i18n
    import paths

_ = i18n._


def file():
    return paths.data_dir() / "liste-objets.json"


def load() -> list[dict]:
    try:
        values = json.loads(file().read_text(encoding="utf-8"))
        return [value for value in values if isinstance(value, dict) and str(value.get("id", "")).isdigit()]
    except (OSError, ValueError):
        return []


def save(values: list[dict]) -> None:
    file().parent.mkdir(parents=True, exist_ok=True)
    temporary = file().with_suffix(".tmp")
    temporary.write_text(json.dumps(values, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(file())


def run(words: list[str]) -> tuple[bool, list[str], list[dict]]:
    """`liste`, `liste ajoute ID [QUANTITÉ] [NOM…]`, `liste retire ID`, `liste vide`."""
    values = load()
    action = words[0].casefold() if words else "liste"
    if action in {"ajoute", "ajouter", "add"} and len(words) > 1 and words[1].lstrip("#").isdigit():
        identifier = words[1].lstrip("#")
        quantity = int(words[2]) if len(words) > 2 and words[2].isdigit() else 1
        name = " ".join(words[3:] if len(words) > 2 and words[2].isdigit() else words[2:]).strip() or _("objet #{id}", id=identifier)
        values = [value for value in values if str(value["id"]) != identifier] + [{"id": int(identifier), "nom": name, "voulu": max(1, quantity)}]
        save(values)
        message = _("Ajouté à ta liste : {name} ×{quantity}.", name=name, quantity=max(1, quantity))
    elif action in {"retire", "retirer", "remove"} and len(words) > 1:
        identifier = words[1].lstrip("#")
        kept = [value for value in values if str(value["id"]) != identifier]
        if len(kept) == len(values):
            return False, [_("Objet #{id} absent de ta liste.", id=identifier)], values
        save(kept)
        values, message = kept, _("Retiré de ta liste : objet #{id}.", id=identifier)
    elif action == "vide":
        save([])
        values, message = [], _("Liste vidée.")
    elif action in {"liste", "list"}:
        message = ""
    else:
        return False, [_("Usage : liste · liste ajoute ID [QUANTITÉ] [NOM] · liste retire ID · liste vide")], values
    lines = ([message] if message else []) + [_("Objets recherchés — {n} (liste locale, sur ce PC).", n=len(values))]
    lines += [f"  - {value['nom']} [#{value['id']}] ×{value.get('voulu', 1)}" for value in values]
    if not values:
        lines.append(_("Ajoute un objet depuis sa fiche (ff14) ou avec `ffxiv-guide liste ajoute ID QUANTITÉ`."))
    return True, lines, values
