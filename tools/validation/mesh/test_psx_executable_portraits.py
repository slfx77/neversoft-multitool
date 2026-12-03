# SPDX-License-Identifier: 0BSD
"""Check the Windows portrait command with the US retail THPS2 executable and folder."""

import argparse
from pathlib import Path
import struct
import subprocess
import tempfile


def portraits(nmt, source, destination, working_directory=None):
    result = subprocess.run(
        [str(nmt), "--no-gui", "generate-actor-thumbnails", str(source), "--size", "48", "-o", str(destination)],
        cwd=working_directory, check=False, capture_output=True, text=True, errors="replace", timeout=120,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    if result.returncode != 0:
        raise RuntimeError(f"Portrait export failed for {source}\n{result.stdout}\n{result.stderr}")

    rendered = list(destination.rglob("*.png"))
    assert len(rendered) == 16, (source, rendered)
    filenames = {path.name for path in rendered}
    assert len(filenames) == 16 and {"hawk2.png", "secret3.png"} <= filenames, (source, filenames)
    for path in rendered:
        with path.open("rb") as image:
            header = image.read(24)
        assert header[:8] == b"\x89PNG\r\n\x1a\n", path
        assert struct.unpack_from(">II", header, 16) == (48, 48), path
    return filenames


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("nmt", type=Path, help="Windows NeversoftMultitool.exe")
    parser.add_argument("executable", type=Path, help="US retail THPS2 SLUS_010.66")
    args = parser.parse_args()
    nmt = args.nmt.resolve(strict=True)
    executable = args.executable.resolve(strict=True)
    if not executable.is_file() or executable.name.upper() != "SLUS_010.66":
        parser.error("Select the original THPS2 SLUS_010.66 file.")

    with tempfile.TemporaryDirectory(prefix="nmt-psx-portraits-") as temporary:
        root = Path(temporary)
        direct = portraits(nmt, executable.name, root / "executable", working_directory=executable.parent)
        assert direct == portraits(nmt, executable.parent, root / "folder")
    print("The THPS2 executable and install folder exported the same 16 stock portrait names.")


if __name__ == "__main__":
    main()
