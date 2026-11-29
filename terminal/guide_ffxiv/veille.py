"""`ff14 --veille`: background watcher that turns the plugin's alerts into desktop notifications.

Every few minutes, while the plugin answers, it asks `alertes` and shows each new alert once
(ids already shown are remembered per character). Every two hours it also asks `historique`,
so the progress history fills itself. Nothing runs while the game is closed.

Settings (config.json, see paths.config_dir()):
    "veille_intervalle": seconds between checks (default 300, minimum 60)
    "alertes_desactivees": list of alert kinds to mute: servant, plafond, reset, objectif,
                           evenement, maintenance, lodestone (all official news)
"""

from __future__ import annotations

import json
import shutil
import subprocess
import sys
import time

try:
    from . import i18n, paths
    from .tui import guide_command, plugin_online
except ImportError:  # run as a plain script
    import i18n
    import paths
    from tui import guide_command, plugin_online

_ = i18n._

HISTORY_EVERY = 2 * 3600


def notify(title: str, text: str) -> bool:
    """Shows a desktop notification with the system's own tool. Returns False when none is available."""
    try:
        if paths.is_windows():
            # Built-in toast API through PowerShell: no module to install.
            def quote(value: str) -> str:
                return value.replace("'", "''").replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
            script = (
                "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null;"
                "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null;"
                "$x = New-Object Windows.Data.Xml.Dom.XmlDocument;"
                f"$x.LoadXml('<toast><visual><binding template=\"ToastGeneric\"><text>{quote(title)}</text><text>{quote(text)}</text></binding></visual></toast>');"
                "$t = [Windows.UI.Notifications.ToastNotification]::new($x);"
                "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier("
                "'{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe').Show($t)"
            )
            subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command", script],
                           check=False, timeout=20, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            return True
        if sys.platform == "darwin":
            subprocess.run(["osascript", "-e", f"display notification {json.dumps(text)} with title {json.dumps(title)}"], check=False, timeout=20)
            return True
        if shutil.which("notify-send"):
            subprocess.run(["notify-send", "--app-name=ff14", "--icon=dialog-information", title, text], check=False, timeout=20)
            return True
    except (OSError, subprocess.SubprocessError):
        return False
    return False


def ask(args: list[str]) -> dict | None:
    """Runs ffxiv-guide --json ARGS and returns the decoded answer, or None."""
    try:
        result = subprocess.run([*guide_command(), "--json", *args], capture_output=True, timeout=120,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        return json.loads(result.stdout.decode("utf-8"))
    except (OSError, subprocess.SubprocessError, ValueError):
        return None


def _state_file():
    return paths.data_dir() / "veille.json"


def _load_state() -> dict:
    try:
        value = json.loads(_state_file().read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def _save_state(state: dict) -> None:
    folder = paths.data_dir()
    folder.mkdir(parents=True, exist_ok=True)
    temporary = folder / "veille.json.tmp"
    temporary.write_text(json.dumps(state, ensure_ascii=False), encoding="utf-8")
    temporary.replace(_state_file())


def check_once(state: dict, muted: set[str], now: float) -> int:
    """One round: new alerts become notifications. Returns how many were shown."""
    profile = ask(["perso"])
    # The first profile line changes with the job; the home world line identifies the character well enough
    # for de-duplication, and the plugin already separates the alerts themselves per character.
    character = next((line for line in (profile or {}).get("lines", []) if any(line.startswith(form) for form in i18n.forms("Monde d’origine : "))), "?")
    seen = state.setdefault("vus", {}).setdefault(character, [])
    reply = ask(["alertes"])
    shown = 0
    if reply and reply.get("ok") and isinstance(reply.get("data"), list):
        for alert in reply["data"]:
            if not isinstance(alert, dict) or alert.get("id") in seen or alert.get("kind") in muted:
                continue
            if notify(_("FFXIV — {titre}", titre=alert.get("title", _("Alerte"))), str(alert.get("text", ""))):
                shown += 1
            seen.append(alert.get("id"))
        del seen[:-500]
    if now - state.get("dernier_historique", 0) >= HISTORY_EVERY:
        if ask(["historique"]) is not None:
            state["dernier_historique"] = now
    return shown


def check_news(state: dict, muted: set[str]) -> int:
    """Official Lodestone news: followed events ending, maintenance soon, new events. Works with the game closed."""
    from datetime import datetime, timezone
    try:
        from . import lodestone
    except ImportError:
        import lodestone
    snapshot = lodestone.Lodestone().refresh()
    if not snapshot.entries:
        return 0
    known = state.get("lodestone_vus")
    if known is None:
        # First run: everything already published counts as seen (no burst of notifications).
        state["lodestone_vus"] = [entry.id for entry in snapshot.entries]
        return 0
    sent = state.setdefault("lodestone_alertes", [])
    shown = 0
    for alert in lodestone.alerts(snapshot, datetime.now(timezone.utc), set(known)):
        if alert["id"] in sent or alert["kind"] in muted:
            continue
        if notify(_("FFXIV — {titre}", titre=alert["title"]), alert["text"]):
            shown += 1
        sent.append(alert["id"])
    del sent[:-500]
    state["lodestone_vus"] = list(dict.fromkeys([*known, *(entry.id for entry in snapshot.entries)]))[-400:]
    return shown


def run(argv: list[str]) -> int:
    paths.setup_console()
    settings = paths.settings()
    interval = max(60, int(settings.get("veille_intervalle", 300) or 300))
    muted = {str(kind) for kind in settings.get("alertes_desactivees", [])}
    once = "--une-fois" in argv
    if "--test" in argv:
        ok = notify(_("FFXIV — test"), _("Les notifications de ff14 fonctionnent."))
        print(_("Notification envoyée.") if ok else _("Aucun outil de notification trouvé (Linux : installe libnotify / notify-send)."))
        return 0 if ok else 1
    print(_("ff14 --veille : vérification toutes les {interval} s (Ctrl+C pour arrêter).", interval=interval), flush=True)
    state = _load_state()
    while True:
        try:
            shown = 0
            if plugin_online():
                shown += check_once(state, muted, time.time())
            if "lodestone" not in muted:
                shown += check_news(state, muted)
            _save_state(state)
            if shown:
                print(time.strftime("%H:%M"), _("{n} notification(s)", n=shown), flush=True)
            if once:
                return 0
            time.sleep(interval)
        except KeyboardInterrupt:
            return 0
