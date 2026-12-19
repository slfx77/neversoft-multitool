"""Render the README's one-table game compatibility summary from docs/game-compatibility.md.

docs/game-compatibility.md is the editable matrix: a table per game with a row per build. The README shows one table
instead, with a row per game and platform. Every build of a game on one platform (demos, prototypes, regional releases,
handset packages) shares that row, which shows the best rating among them; builds marked "out of scope" are left out.
"""

import argparse
import re
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
MATRIX = "docs/game-compatibility.md"
START = "<!-- game-compatibility:begin -->"
END = "<!-- game-compatibility:end -->"
README_INTRO = "## Game support\n\n"
# Rating -> README symbol, in the order a merged cell prefers them.
SYMBOLS = {"S": "\u2713", "P": "\u25d0", "CLI": "CLI", "?": "?", "No": "\u2717", "N/A": "n/a"}
LEGEND = ("**\u2713** works \u00b7 **\u25d0** partly works \u00b7 **\u2717** not available \u00b7 "
          "**CLI** command line only \u00b7 **?** not rated yet \u00b7 **n/a** the game has no such content")


def marked_section(text):
    if text.count(START) != 1 or text.count(END) != 1:
        raise ValueError("Expected exactly one marked game compatibility section")
    start = text.index(START)
    return start, text.index(END, start) + len(END)


def cells(line):
    return [cell.strip() for cell in line.strip().strip("|").split("|")]


def best(ratings):
    found = {part.strip() for rating in ratings for part in rating.split(" / ")}
    unknown = found - set(SYMBOLS)
    if unknown:
        raise ValueError(f"Unknown ratings: {sorted(unknown)}")
    return next(SYMBOLS[rating] for rating in SYMBOLS if rating in found)


def summary(block):
    """The README block: legend, one table and a pointer to the editable matrix."""
    columns, rows, left_out = None, [], 0
    for game, body in re.findall(r"<summary>(.*?) \(\d+ builds?\)</summary>(.*?)</details>", block, re.DOTALL):
        platforms = {}
        for line in body.splitlines():
            if not line.startswith("|") or line.startswith("|---"):
                continue
            row = cells(line)
            if row[0] == "Platform":
                if columns not in (None, row[2:]):
                    raise ValueError(f"{game}: its columns differ from the other games'")
                columns = row[2:]
                continue
            if "out of scope" in row[1]:
                left_out += 1
                continue
            platforms.setdefault(row[0], []).append(row[2:])
        for i, (platform, builds) in enumerate(platforms.items()):
            label = f"[{game}]({MATRIX})" if i == 0 else ""
            rows.append([label, platform, *(best(column) for column in zip(*builds, strict=True))])
    if not rows:
        raise ValueError("No game tables found in the marked section")
    lines = [START, "", f"{LEGEND}.", "",
             "| " + " | ".join(["Game", "Platform", *columns]) + " |",
             "|" + "---|" * (len(columns) + 2)]
    lines += ["| " + " | ".join(row) + " |" for row in rows]
    note = ("A row covers every build of the game on that platform (demos, prototypes, regional releases and handset "
            "packages) and shows the best rating among them. [Game compatibility](" + MATRIX + ") rates each build, "
            "explains every rating and lists the current work.")
    if left_out:
        note += f" {left_out} catalogued build{'s' if left_out != 1 else ''} outside the project scope "
        note += "are not shown." if left_out != 1 else "is not shown."
    return "\n".join([*lines, "", note, "", END])


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="report whether README matches")
    mode.add_argument("--stdout", action="store_true", help="print the proposed README without changing it")
    parser.add_argument("--readme", default=str(ROOT / "README.md"), help="the README to update")
    args = parser.parse_args()
    source = (ROOT / MATRIX).read_text(encoding="utf-8").replace("\r\n", "\n")
    start, end = marked_section(source)
    block = summary(source[start:end])

    readme = Path(args.readme)
    with readme.open(encoding="utf-8", newline="") as stream:
        current = stream.read()
    newline = "\r\n" if "\r\n" in current else "\n"
    if START in current or END in current:
        start, end = marked_section(current)
        result = current[:start] + block.replace("\n", newline) + current[end:]
    else:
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
