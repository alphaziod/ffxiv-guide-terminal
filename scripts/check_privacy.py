#!/usr/bin/env python3
"""Fails when a tracked file contains private data: home paths, e-mail addresses, or any word
listed in the local, untracked file `.prive` (one per line: character name, home world, user name…).

    python3 scripts/check_privacy.py          # used by CI and before every push
"""
import re
import subprocess
import sys
from pathlib import Path

root = Path(__file__).resolve().parents[1]
patterns = [
    (re.compile(r"/home/(?!runner\b|user\b|USER\b)[a-z_][a-z0-9_-]*/"), "chemin personnel Linux"),
    (re.compile(r"/Users/(?!runner\b|user\b)[A-Za-z][\w.-]*/"), "chemin personnel macOS"),
    (re.compile(r"[A-Za-z]:\\{1,2}Users\\{1,2}(?!runneradmin|user\b|USER\b|Public)[A-Za-z][\w.-]*"), "chemin personnel Windows"),
    (re.compile(r"Z:\\{1,2}home\\{1,2}(?!user\b)[a-z]", re.I), "chemin Wine personnel"),
    (re.compile(r"/mnt/[\w.-]+/"), "point de montage local"),
    (re.compile(r"[\w.+-]+@(?!anthropic\.com|users\.noreply\.github\.com|example\.(?:com|org))[\w-]+\.[a-z]{2,}"), "adresse e-mail"),
]
private_file = root / ".prive"
words = [line.strip() for line in private_file.read_text(encoding="utf-8").splitlines()
         if line.strip() and not line.startswith("#")] if private_file.exists() else []

files = [name for name in subprocess.run(["git", "ls-files", "-z"], cwd=root, capture_output=True, check=True)
         .stdout.decode("utf-8").split("\0") if name]
problems = []
for name in files:
    path = root / name
    if name == "scripts/check_privacy.py" or not path.is_file():
        continue
    try:
        text = path.read_text(encoding="utf-8")
    except (UnicodeDecodeError, OSError):
        continue
    for number, line in enumerate(text.splitlines(), 1):
        for pattern, label in patterns:
            if pattern.search(line):
                problems.append(f"{name}:{number}: {label}")
        for word in words:
            if re.search(rf"(?<![\w]){re.escape(word)}(?![\w])", line, re.I):
                problems.append(f"{name}:{number}: mot privé de .prive")

if problems:
    print("Données privées possibles :", *problems, sep="\n  ")
    sys.exit(1)
print(f"Aucune donnée privée trouvée ({len(files)} fichiers, {len(words)} mot(s) privé(s) vérifié(s)).")
