"""Entry point for the standalone ffxiv-guide executable (PyInstaller)."""
import sys

from guide_ffxiv.cli import main

sys.exit(main())
