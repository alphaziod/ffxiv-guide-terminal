"""Languages of the guide: the four of the game's Party Finder (fr, en, de, ja).

French is the source language: every text is written in French and that exact text is the key of the
`locales/<lang>.json` catalogues. Choice of the language, first match wins:
`--langue` (moved into FFXIV_GUIDE_LANG at start-up) > FFXIV_GUIDE_LANG > "langue" in config.json >
the system language (LANG, LC_ALL, LC_MESSAGES, Windows UI language) > English for any other language.
"""
from __future__ import annotations

import json
import locale
import os
import sys
import time
from functools import lru_cache
from pathlib import Path

LANGUAGES = ("fr", "en", "de", "ja")
NAMES = {"fr": "Français", "en": "English", "de": "Deutsch", "ja": "日本語"}
HERE = Path(__file__).resolve().parent


def normalize(value: str | None) -> str | None:
    """'fr_FR.UTF-8', 'de-DE', 'Japanese_Japan.932', 'english' → one of LANGUAGES, or None."""
    if not value:
        return None
    text = value.strip().lower().replace("-", "_")
    for code, words in (("fr", ("fr", "french", "français", "francais")), ("en", ("en", "english")),
                        ("de", ("de", "german", "deutsch")), ("ja", ("ja", "jp", "japanese", "日本語"))):
        head = text.split(".")[0].split("_")[0]
        if head in words or text in words:
            return code
    return None


def system_language() -> str | None:
    for variable in ("LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE"):
        found = normalize(os.environ.get(variable, "").split(":")[0])
        if found:
            return found
    if sys.platform == "win32":
        try:
            import ctypes

            primary = ctypes.windll.kernel32.GetUserDefaultUILanguage() & 0x3FF
            return {0x0C: "fr", 0x09: "en", 0x07: "de", 0x11: "ja"}.get(primary)
        except (AttributeError, OSError):
            pass
    try:
        return normalize(locale.getlocale()[0])
    except (ValueError, TypeError):
        return None


_remembered: tuple[float, str | None, str] | None = None


def current() -> str:
    """The language to use now (never None). Re-read at most every 2 s, at once when FFXIV_GUIDE_LANG changes."""
    global _remembered
    variable = os.environ.get("FFXIV_GUIDE_LANG")
    now = time.monotonic()
    if _remembered and _remembered[1] == variable and now - _remembered[0] < 2:
        return _remembered[2]
    chosen = normalize(variable)
    if not chosen:
        try:
            from . import paths
        except ImportError:  # run as a script (tui.py)
            import paths
        chosen = normalize(str(paths.settings().get("langue") or "")) or system_language() or "en"
    _remembered = (now, variable, chosen)
    return chosen


def forget() -> None:
    """After changing the "langue" setting."""
    global _remembered
    _remembered = None


def take_option(argv: list[str]) -> list[str]:
    """Removes `--langue X` / `--langue=X` from argv and exports it for this process and its children."""
    rest, index = [], 0
    while index < len(argv):
        word = argv[index]
        value = None
        if word == "--langue" and index + 1 < len(argv):
            value, index = argv[index + 1], index + 2
        elif word.startswith("--langue="):
            value, index = word.split("=", 1)[1], index + 1
        else:
            rest.append(word)
            index += 1
            continue
        code = normalize(value)
        if not code:
            print(f"--langue : choisis parmi {', '.join(LANGUAGES)}", file=sys.stderr)
            sys.exit(2)
        os.environ["FFXIV_GUIDE_LANG"] = code
    return rest


@lru_cache(maxsize=None)
def catalogue(language: str) -> dict[str, str]:
    if language == "fr":
        return {}
    try:
        return json.loads((HERE / "locales" / f"{language}.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def _(text: str, /, **values) -> str:
    """The text in the current language (the French text itself when no translation exists), then formatted."""
    translated = catalogue(current()).get(text, text) or text
    return translated.format(**values) if values else translated


def forms(text: str) -> list[str]:
    """Every language's version of a French text (French first), for markers read back from plugin answers."""
    found = [text]
    for language in LANGUAGES[1:]:
        translated = catalogue(language).get(text)
        if translated and translated not in found:
            found.append(translated)
    return found
