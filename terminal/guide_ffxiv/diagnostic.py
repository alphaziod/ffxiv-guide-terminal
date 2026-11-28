"""`version` and `diagnostic`: answered by the terminal itself, so they work even when the plugin does not.

The plugin writes its identity in the "ready" file when it starts (version, DLL path, DLL time).
Comparing that with the DLL on disk tells whether a newer DLL was installed while the game kept the
old one loaded (Dalamud's automatic reload of dev plugins does not fire under Wine).
"""

from __future__ import annotations

import json
import os
import platform
import shutil
import sys
import time
import urllib.request
from pathlib import Path, PureWindowsPath

try:
    from . import __version__, paths
except ImportError:  # run as a plain script
    import paths
    from __init__ import __version__


def identity(bridge: Path) -> dict | None:
    """What the running plugin wrote at start-up, {"version": "< 1.0"} for older plugins, None when absent."""
    try:
        text = (bridge / "ready").read_text(encoding="utf-8").strip()
    except OSError:
        return None
    if text == "1":
        return {"version": "< 1.0"}
    try:
        value = json.loads(text)
        return value if isinstance(value, dict) else None
    except ValueError:
        return None


def local_path(path: str) -> Path | None:
    """The plugin's DLL path as seen from this terminal (Wine's Z: drive is the Linux root)."""
    if not path:
        return None
    if paths.is_windows():
        return Path(path)
    windows = PureWindowsPath(path)
    if windows.drive.upper() == "Z:":
        return Path("/", *windows.parts[1:])
    if not windows.drive:
        return Path(path)
    return None  # another Wine drive: not reachable from here without the prefix


def installed(identity_: dict) -> dict:
    """The DLL file on disk: its time and the version of its manifest (GuideFFXIVTerminal.json)."""
    dll = local_path(str(identity_.get("dll", "")))
    if dll is None or not dll.is_file():
        return {}
    result = {"path": str(dll), "time": int(dll.stat().st_mtime)}
    try:
        result["version"] = json.loads(dll.with_suffix(".json").read_text(encoding="utf-8")).get("AssemblyVersion", "")
    except (OSError, ValueError):
        pass
    return result


def stale_warning(bridge: Path) -> str | None:
    """A sentence when the game runs an older plugin than the DLL installed, else None."""
    info = identity(bridge)
    if not info or info.get("version") == "< 1.0":
        return None
    disk = installed(info)
    if disk.get("time", 0) > int(info.get("dllTime", 0) or 0) + 2:
        newer = f" ({disk['version']})" if disk.get("version") else ""
        return (f"Une nouvelle version du plugin est installée{newer} mais le jeu utilise encore l’ancienne "
                f"({info.get('version', '?')}). Dans le jeu : /xlplugins → désactive puis réactive Guide FFXIV Terminal.")
    return None


def _reachable(url: str) -> tuple[bool, str]:
    start = time.monotonic()
    try:
        request = urllib.request.Request(url, headers={"User-Agent": "GuideFFXIVTerminal"})
        with urllib.request.urlopen(request, timeout=8) as response:
            return 200 <= response.status < 300, f"{(time.monotonic() - start) * 1000:.0f} ms"
    except Exception as error:  # noqa: BLE001 - any failure is a finding here
        return False, type(error).__name__


def report(ask) -> tuple[list[str], dict, bool]:
    """Checks everything. `ask(args)` sends a request to the plugin and returns (ok, lines, seconds)."""
    bridge = paths.find_bridge()
    info = identity(bridge)
    lines = [f"Diagnostic — terminal {__version__}, Python {platform.python_version()}, {platform.system()} {platform.release()}."]
    data: dict = {"terminal": __version__, "python": platform.python_version(), "systeme": platform.system(), "dossier": str(bridge)}
    healthy = True

    lines.append(f"Dossier de dialogue : {bridge}" + ("" if bridge.is_dir() else " (absent)"))
    if info is None:
        healthy = False
        lines.append("✗ Plugin : pas de signe de vie. Lance le jeu, active Guide FFXIV Terminal dans /xlplugins.")
        others = [str(path) for path in paths.bridge_candidates() if path != bridge]
        if others:
            lines.append("  Autres emplacements cherchés : " + " ; ".join(others[:4]))
    else:
        data["plugin"] = info
        lines.append(f"✓ Plugin chargé : version {info.get('version', '?')}" + (f", jeu {info['game']}" if info.get("game") else ""))
        if info.get("version") == "< 1.0":
            healthy = False
            lines.append("✗ Le jeu utilise un plugin antérieur à 1.0 : /xlplugins → désactive puis réactive Guide FFXIV Terminal.")
        elif warning := stale_warning(bridge):
            healthy = False
            lines.append("✗ " + warning)
        elif disk := installed(info):
            lines.append(f"✓ DLL sur le disque identique à celle chargée ({disk.get('version', '?')}).")
        ok, answer, seconds = ask(["perso"])
        data["reponse_plugin"] = {"ok": ok, "secondes": round(seconds, 2)}
        if ok:
            lines.append(f"✓ Le plugin répond ({seconds:.2f} s) : {answer[0] if answer else ''}")
        else:
            healthy = False
            lines.append(f"✗ Le plugin ne répond pas correctement : {answer[0] if answer else 'pas de réponse'}")

    for name, url in (("Universalis", "https://universalis.app/api/v2/data-centers"),
                      ("PaissaDB", "https://paissadb.zhu.codes/worlds/33")):
        ok, detail = _reachable(url)
        data.setdefault("sources", {})[name] = {"ok": ok, "detail": detail}
        lines.append(f"{'✓' if ok else '✗'} {name} : {'joignable' if ok else 'injoignable'} ({detail})")

    notifier = "toast Windows" if paths.is_windows() else ("osascript" if sys.platform == "darwin" else
                                                           ("notify-send" if shutil.which("notify-send") else None))
    lines.append(f"{'✓' if notifier else '·'} Notifications : {notifier or 'aucun outil (installe libnotify / notify-send)'}")
    if str(paths.settings().get("assistant") or "chatgpt") == "claude":
        lines.append(f"{'✓' if shutil.which('claude') else '·'} Questions libres (Claude Code) : {'disponibles' if shutil.which('claude') else 'non installé, facultatif'}")
    else:
        lines.append("✓ Questions libres : prompt ChatGPT à copier-coller (rien n’est envoyé ; réglage « assistant »: \"claude\" pour Claude Code)")
    lines.append(f"Réglages : {paths.config_dir() / 'config.json'} · données du terminal : {paths.data_dir()}")
    lines.insert(1, "Tout fonctionne." if healthy else "Un ou plusieurs problèmes, détail ci-dessous.")
    return lines, data, healthy


def version_lines() -> tuple[list[str], dict]:
    bridge = paths.find_bridge()
    info = identity(bridge) or {}
    disk = installed(info) if info else {}
    data = {"terminal": __version__, "plugin_charge": info.get("version"), "plugin_installe": disk.get("version"),
            "jeu": info.get("game"), "python": platform.python_version(), "systeme": f"{platform.system()} {platform.release()}"}
    lines = [
        f"Terminal (ffxiv-guide, ff14) : {__version__}",
        f"Plugin chargé dans le jeu : {info.get('version') or 'aucun (jeu fermé ou plugin désactivé)'}",
        f"Plugin installé sur le disque : {disk.get('version') or 'inconnu'}",
        f"Version du jeu : {info.get('game') or 'inconnue (plugin non chargé)'}",
        f"Système : {data['systeme']} · Python {data['python']}",
    ]
    if warning := stale_warning(bridge):
        lines.append("⚠ " + warning)
    return lines, data


def environment_summary() -> dict:
    return {"os": os.name, "platform": sys.platform}
