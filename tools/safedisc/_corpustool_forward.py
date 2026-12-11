"""Compatibility bridge to the single SafeDisc implementation in CorpusTool."""

import os
from pathlib import Path
import sys


def forward(namespace: dict) -> None:
    legacy_script = Path(namespace["__file__"]).resolve()
    configured_root = os.environ.get("CORPUSTOOL_ROOT")
    root = (Path(configured_root).expanduser().resolve() if configured_root
            else legacy_script.parents[3] / "CorpusTool")
    target = root / "tools" / "safedisc" / legacy_script.name
    if target.resolve() == legacy_script or not target.is_file():
        raise ImportError(
            f"SafeDisc tooling moved to CorpusTool; missing {target}. "
            "Keep the repositories side by side or set CORPUSTOOL_ROOT "
            "to the CorpusTool checkout."
        )
    sys.path.insert(0, str(target.parent))
    # Execute in the importing module's namespace so dataclasses, private names,
    # and callers that import these historical module names keep working.
    namespace["__file__"] = str(target)
    if namespace["__name__"] == "__main__":
        sys.argv[0] = str(target)
    exec(compile(target.read_bytes(), str(target), "exec"), namespace)
