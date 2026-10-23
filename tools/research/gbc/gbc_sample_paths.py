"""Make the shared profile-aware sample resolver available to standalone GBC scripts."""
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "common"))
from sample_paths import build_dir, gbc_rom  # noqa: E402, F401
