"""Render the development compatibility matrix for the NMT README."""

import argparse
import posixpath
import re
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
START = "<!-- game-compatibility:begin -->"
END = "<!-- game-compatibility:end -->"
README_INTRO = (
    "## Game compatibility\n\n"
    "The matrix tracks the development branch. "
    "[Editable matrix and supporting evidence](docs/game-compatibility.md)\n\n"
)


def marked_section(text):
    if text.count(START) != 1 or text.count(END) != 1:
        raise ValueError("Expected exactly one marked game compatibility section")
    start = text.index(START)
    return start, text.index(END, start) + len(END)


def group_j2me_builds(block):
    def group_game(match):
        lines = match[0].splitlines(keepends=True)
        build_indices = [i for i, line in enumerate(lines) if line.startswith("| J2ME |")]
        if len(build_indices) < 2:
            return match[0]

        rows = [lines[i].strip().strip("|").split("|")[2:] for i in build_indices]
        ratings = [" / ".join(dict.fromkeys(cell.strip() for cell in column))
                   for column in zip(*rows, strict=True)]
        first = build_indices[0]
        newline = "\r\n" if lines[first].endswith("\r\n") else "\n"
        lines[first] = "| " + " | ".join(["J2ME", f"{len(rows)} builds", *ratings]) + " |" + newline
        for i in reversed(build_indices[1:]):
            del lines[i]
        return "".join(lines)

    block = re.sub(r"<details>.*?</details>", group_game, block, flags=re.DOTALL)
    return block.replace(
        "Each catalogued handset package, demo, prototype and revision has its own row.",
        "Each game has one J2ME row. A cell lists multiple ratings when builds differ. "
        "Individual handset builds appear in the editable matrix.",
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="report whether README matches")
    mode.add_argument("--stdout", action="store_true", help="print the proposed README without changing it")
    args = parser.parse_args()
    source = (ROOT / "docs/game-compatibility.md").read_text(encoding="utf-8")
    start, end = marked_section(source)
    block = group_j2me_builds(source[start:end])
    # The README lives one directory above the editable table and its evidence links.
    block = re.sub(r"\]\((?!/)([^)#:\s]+)(#[^)]*)?\)",
                   lambda m: "](" + posixpath.normpath(posixpath.join("docs", m[1]))
                   + (m[2] or "") + ")", block)
    block = re.sub(r"\]\((#[^)]*)\)", r"](docs/game-compatibility.md\1)", block)

    readme = ROOT / "README.md"
    with readme.open(encoding="utf-8", newline="") as stream:
        current = stream.read()
    newline = "\r\n" if "\r\n" in current else "\n"
    if START in current or END in current:
        start, end = marked_section(current)
        result = current[:start] + block.replace("\n", newline) + current[end:]
    else:
        # A stable-release README can predate the development matrix.
        heading = re.search(r"^## ", current, re.MULTILINE)
        offset = heading.start() if heading else len(current)
        section = (README_INTRO + block + "\n\n").replace("\n", newline)
        result = current[:offset].rstrip("\r\n") + newline * 2 + section + current[offset:]
    if args.stdout:
        sys.stdout.buffer.write(result.encode("utf-8"))
        return 0
    if result == current:
        return 0
    if args.check:
        print("README game compatibility differs from docs/game-compatibility.md")
        return 1
    with readme.open("w", encoding="utf-8", newline="") as stream:
        stream.write(result)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
