# SPDX-License-Identifier: 0BSD
"""Compare a stock NMT publication with the same source rebuilt with a modified IDCT."""

import argparse
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
from tempfile import TemporaryDirectory


FRAME_SIZE = 16
STOCK_LEVELS = (128, 160, 128)
SECTOR_BYTES = 2336


def make_str():
    """Encode three DC-only frames using the STR v2 layout of StrPosterFixture."""
    sectors = bytearray(len(STOCK_LEVELS) * 10 * SECTOR_BYTES)
    for frame, brightness in enumerate(STOCK_LEVELS):
        luma_dc = 4 * (brightness - STOCK_LEVELS[0])
        frame_offset = frame * 10 * SECTOR_BYTES
        sectors[frame_offset + 2] = 0x48
        struct.pack_into(
            "<HHHHIIHH", sectors, frame_offset + 8, 0x0160, 0x8001, 0, 1,
            frame + 100, 2016, FRAME_SIZE, FRAME_SIZE,
        )
        # Each macroblock stores two chroma blocks and four luma blocks.
        # Each block is ten signed DC bits followed by the two-bit EOB code.
        codes = [2, 2] + [((luma_dc & 1023) << 2) | 2] * 4
        bits = "".join(f"{code:012b}" for code in codes).ljust(80, "0")
        words = [int(bits[i:i + 16], 2) for i in range(0, len(bits), 16)]
        struct.pack_into("<9H", sectors, frame_offset + 40, 0, 0x3800, 1, 2, *words)
        for audio in range(1, 10):
            sectors[frame_offset + audio * SECTOR_BYTES + 2] = 0x04
    return sectors


def require_notices(executable):
    for relative in ("THIRD-PARTY-NOTICES.md", "LICENSES/LGPL-2.1-or-later.txt"):
        notice = executable.parent / relative
        if not notice.is_file() or not notice.stat().st_size:
            raise ValueError(f"Missing or empty notice {notice}")


def execute(arguments, environment, cwd=None):
    result = subprocess.run(
        arguments, cwd=cwd, env=environment, stdin=subprocess.DEVNULL, capture_output=True,
        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
        timeout=45, check=False,
    )
    if result.returncode:
        message = (result.stdout + result.stderr).decode("utf-8", "replace")[-2000:].strip()
        raise RuntimeError(f"{Path(arguments[0]).name} exited with {result.returncode}\n{message}")
    return result


def decode_publication(executable, source, destination, ffmpeg, ffprobe, environment):
    report = execute(
        [executable, "--no-gui", "str", source, "--output", destination, "--verbose"], environment,
        cwd=source.parent,
    )
    if b"were written black" in report.stdout.lower():
        raise ValueError(f"{executable} substituted black STR frames")
    video = destination / "idct.mp4"
    metadata = execute(
        [ffprobe, "-v", "error", "-select_streams", "v:0", "-show_entries",
         "stream=width,height", "-of", "json", video],
        environment,
    )
    streams = json.loads(metadata.stdout)["streams"]
    if streams != [{"width": FRAME_SIZE, "height": FRAME_SIZE}]:
        raise ValueError(f"{executable} emitted unexpected video dimensions")
    decoded = execute(
        [ffmpeg, "-v", "error", "-i", video, "-map", "0:v:0", "-an", "-threads:v", "1",
         "-pix_fmt", "rgb24", "-f", "rawvideo", "-"],
        environment,
    ).stdout
    frame_bytes = FRAME_SIZE * FRAME_SIZE * 3
    if len(decoded) != len(STOCK_LEVELS) * frame_bytes:
        raise ValueError(f"{executable} emitted an unexpected frame count")
    levels = tuple(
        sum(decoded[start:start + frame_bytes]) / frame_bytes
        for start in range(0, len(decoded), frame_bytes)
    )
    if min(levels) < 100:
        raise ValueError(f"{executable} emitted a dark frame in the IDCT fixture")
    return decoded, levels


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stock", type=Path, help="original published NMT executable")
    parser.add_argument("replacement", type=Path, help="matching publication with the modified IDCT")
    args = parser.parse_args()
    try:
        stock, replacement = (path.resolve(strict=True) for path in (args.stock, args.replacement))
        if stock == replacement or not stock.is_file() or not replacement.is_file():
            raise ValueError("Supply two separate published executables")
        for executable in (stock, replacement):
            require_notices(executable)
        ffmpeg = shutil.which("ffmpeg")
        ffprobe = shutil.which("ffprobe")
        if ffmpeg is None or ffprobe is None:
            raise ValueError("FFmpeg and FFprobe must be available on PATH")
        environment = dict(os.environ, LANG="en_US.UTF-8", LC_ALL="en_US.UTF-8")
        ffmpeg, ffprobe = Path(ffmpeg).absolute(), Path(ffprobe).absolute()
        environment["PATH"] = str(ffmpeg.parent) + os.pathsep + environment.get("PATH", "")
        with TemporaryDirectory(prefix="nmt-idct-") as temp:
            root = Path(temp)
            source = root / "input"
            source.mkdir()
            (source / "idct.str").write_bytes(make_str())
            original, stock_levels = decode_publication(stock, source, root / "stock", ffmpeg, ffprobe, environment)
            modified, modified_levels = decode_publication(
                replacement, source, root / "replacement", ffmpeg, ffprobe, environment,
            )
        if any(abs(actual - expected) > 4 for actual, expected in zip(stock_levels, STOCK_LEVELS)):
            raise ValueError(f"Stock output differs from the fixture's expected luma levels {stock_levels}")
        changed = sum(before != after for before, after in zip(original, modified))
        if not changed:
            raise ValueError("The replacement did not change the decoded RGB bytes")
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        parser.exit(1, f"{error}\n")
    print(f"Both publications converted all three frames. The IDCT replacement changed {changed} of {len(original)} RGB bytes.")
    print("Mean RGB by frame", tuple(round(level, 2) for level in stock_levels), "→",
          tuple(round(level, 2) for level in modified_levels))


if __name__ == "__main__":
    main()
