#!/bin/sh
# Linux shortcut for scripts/tester_en_jeu.py (Windows: python scripts\tester_en_jeu.py).
exec python3 "$(dirname "$0")/scripts/tester_en_jeu.py" "$@"
