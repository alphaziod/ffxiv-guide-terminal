#!/bin/sh
# Installs the terminal side of Guide FFXIV Terminal (commands `ffxiv-guide` and `ff14`) for the
# current user, without root. Works with bash, zsh, fish and other shells (POSIX sh script).
#
#   sh install.sh               install or update (keeps every setting and character data)
#   sh install.sh --uninstall   remove the commands (character data and settings are kept)
#
# The plugin itself is installed from Dalamud (see README: custom repository).
# Uses, in this order: uv, pipx, or a private virtual environment in ~/.local/share/ffxiv-guide.

set -eu
here=$(cd "$(dirname "$0")/.." && pwd)
source_dir="$here/terminal"
[ -f "$source_dir/pyproject.toml" ] || source_dir="git+https://github.com/alphaziod/ffxiv-guide-terminal#subdirectory=terminal"
data_home=${XDG_DATA_HOME:-"$HOME/.local/share"}
venv="$data_home/ffxiv-guide/venv"
bin_dir="$HOME/.local/bin"

say() { printf '%s\n' "$*"; }

uninstall() {
    if command -v uv >/dev/null 2>&1 && uv tool list 2>/dev/null | grep -q '^guide-ffxiv-terminal'; then
        uv tool uninstall guide-ffxiv-terminal
    elif command -v pipx >/dev/null 2>&1 && pipx list 2>/dev/null | grep -q 'guide-ffxiv-terminal'; then
        pipx uninstall guide-ffxiv-terminal
    fi
    for command in ffxiv-guide ff14; do
        if [ -L "$bin_dir/$command" ] || grep -qs 'ffxiv-guide/venv' "$bin_dir/$command"; then rm -f "$bin_dir/$command"; fi
    done
    rm -rf "$venv"
    say "Commandes retirées. Réglages et données des personnages conservés."
    exit 0
}

[ "${1:-}" = "--uninstall" ] && uninstall

if command -v uv >/dev/null 2>&1; then
    uv tool install --force --reinstall "$source_dir"
elif command -v pipx >/dev/null 2>&1; then
    pipx install --force "$source_dir"
else
    python=$(command -v python3 || command -v python || true)
    [ -n "$python" ] || { say "Python 3.10 ou plus est requis (paquet python3 de ta distribution)."; exit 1; }
    "$python" -c 'import sys; sys.exit(sys.version_info < (3, 10))' || { say "Python 3.10 ou plus est requis."; exit 1; }
    "$python" -m venv "$venv"
    "$venv/bin/python" -m pip install --quiet --upgrade pip
    "$venv/bin/python" -m pip install --quiet --upgrade "$source_dir"
    mkdir -p "$bin_dir"
    for command in ffxiv-guide ff14; do
        printf '#!/bin/sh\nexec "%s" "$@"\n' "$venv/bin/$command" > "$bin_dir/$command"
        chmod +x "$bin_dir/$command"
    done
fi

case ":$PATH:" in
    *":$bin_dir:"*) ;;
    *) say "Ajoute $bin_dir à ton PATH (bash/zsh : export PATH=\"$bin_dir:\$PATH\" ; fish : fish_add_path $bin_dir)." ;;
esac
say "Installé : ffxiv-guide et ff14. Essaie : ff14"
say "Notifications : ff14 --veille (ff14 --veille --test pour vérifier)."
