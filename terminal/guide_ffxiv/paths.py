"""Where things live on each system: the plugin's dialogue folder and our own files.

The plugin (inside the game) and the terminal talk through files in the plugin's config
folder. That folder depends on how the game is launched:

* Windows, XIVLauncher:            %APPDATA%\\XIVLauncher\\pluginConfigs\\GuideFFXIVTerminal\\terminal
* Linux, XIVLauncher.Core:         ~/.xlcore/pluginConfigs/GuideFFXIVTerminal/terminal
* Linux, XIVLauncher.Core Flatpak: ~/.var/app/dev.goats.xivlauncher/data/xlcore/pluginConfigs/…
* Linux, Steam/Proton launcher:    …/compatdata/39210/pfx/drive_c/users/steamuser/AppData/Roaming/XIVLauncher/pluginConfigs/…
* macOS, XIV on Mac:               ~/Library/Application Support/XIV on Mac/pluginConfigs/…

FFXIV_GUIDE_DIR, or "bridge" in the config file, overrides the search. When several folders
exist, the one whose plugin answered most recently wins.
"""

from __future__ import annotations

import json
import os
import sys
from pathlib import Path

PLUGIN = "GuideFFXIVTerminal"
APP = "ffxiv-guide"


def is_windows() -> bool:
    return os.name == "nt"


def config_dir() -> Path:
    """Our own settings (not character data)."""
    if is_windows():
        return Path(os.environ.get("APPDATA") or Path.home() / "AppData/Roaming") / APP
    if sys.platform == "darwin":
        return Path.home() / "Library/Application Support" / APP
    return Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config") / APP


def data_dir() -> Path:
    """Our own data: favourites, notification state, assistant scratch folder."""
    if is_windows():
        return Path(os.environ.get("LOCALAPPDATA") or Path.home() / "AppData/Local") / APP
    if sys.platform == "darwin":
        return Path.home() / "Library/Application Support" / APP
    return Path(os.environ.get("XDG_DATA_HOME") or Path.home() / ".local/share") / APP


def settings() -> dict:
    """config.json, or {} when missing or unreadable."""
    try:
        value = json.loads((config_dir() / "config.json").read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def save_settings(values: dict) -> None:
    folder = config_dir()
    folder.mkdir(parents=True, exist_ok=True)
    temporary = folder / "config.json.tmp"
    temporary.write_text(json.dumps(values, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(folder / "config.json")


def _plugin_config_roots() -> list[Path]:
    home = Path.home()
    roots: list[Path] = []
    if is_windows():
        appdata = os.environ.get("APPDATA")
        if appdata:
            roots.append(Path(appdata) / "XIVLauncher")
            roots.append(Path(appdata) / "XIVLauncherCN")
    else:
        roots.append(home / ".xlcore")
        roots.append(home / ".var/app/dev.goats.xivlauncher/data/xlcore")
        for steam in (home / ".steam/steam", home / ".local/share/Steam", home / ".var/app/com.valvesoftware.Steam/.local/share/Steam"):
            roots.append(steam / "steamapps/compatdata/39210/pfx/drive_c/users/steamuser/AppData/Roaming/XIVLauncher")
        roots.append(home / "Library/Application Support/XIV on Mac")
    return roots


def bridge_candidates() -> list[Path]:
    """Every dialogue folder that may exist on this machine, most likely first."""
    explicit = os.environ.get("FFXIV_GUIDE_DIR") or settings().get("bridge")
    if explicit:
        return [Path(explicit).expanduser()]
    return [root / "pluginConfigs" / PLUGIN / "terminal" for root in _plugin_config_roots()]


def find_bridge() -> Path:
    """The dialogue folder of the running plugin, or the most likely one when none answers."""
    candidates = bridge_candidates()
    ready = [path for path in candidates if (path / "ready").is_file()]
    if ready:
        return max(ready, key=lambda path: (path / "ready").stat().st_mtime)
    existing = [path for path in candidates if path.parent.is_dir()]
    return (existing or candidates)[0]


def setup_console() -> None:
    """UTF-8 output and ANSI colours on every terminal (CMD, PowerShell 5.1/7, Windows Terminal)."""
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except (AttributeError, ValueError):
            pass
    if is_windows():
        try:
            import ctypes

            kernel = ctypes.windll.kernel32
            for handle_id in (-11, -12):  # STD_OUTPUT_HANDLE, STD_ERROR_HANDLE
                handle = kernel.GetStdHandle(handle_id)
                mode = ctypes.c_uint32()
                if kernel.GetConsoleMode(handle, ctypes.byref(mode)):
                    kernel.SetConsoleMode(handle, mode.value | 0x0004)  # ENABLE_VIRTUAL_TERMINAL_PROCESSING
            kernel.SetConsoleOutputCP(65001)
        except (AttributeError, OSError):
            pass
