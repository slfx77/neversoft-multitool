"""Locate files inside Sample/Builds/{Game}/ regardless of in-disc directory layout.

CorpusTool emits builds as a verbatim mirror of the original game disc tree
(with archives unpacked in-place), so files don't live in predictable format folders.
This module provides name-based lookup with one-time recursive indexing per build.

Usage:
    from sample_paths import find, find_all

    skin = find("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)",
                "skater_lasek.skin.ps2")
    if skin is None:
        raise SystemExit("Sample build not populated; generate it with ../CorpusTool (see CLAUDE.md, Sample Data)")

    all_skins = find_all("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)",
                         "*.skin.ps2")
"""
from pathlib import Path
from functools import lru_cache
import json
import os

REPO_ROOT = Path(__file__).resolve().parents[2]
SAMPLE_BUILDS = REPO_ROOT / "Sample" / "Builds"


def _valid_name(name: str) -> str:
    if (not isinstance(name, str) or not name.strip() or name in (".", "..")
            or name.endswith((".", " "))
            or any(ord(c) < 32 or 127 <= ord(c) <= 159 or c in '\\/:*?"<>|' for c in name)):
        raise ValueError("Corpus build names must be single directory names")
    return name


@lru_cache(maxsize=8)
def _profile_aliases(path: Path, modified: int, size: int) -> dict[str, str]:
    """Only naming metadata is read; ownership remains in the private profile."""
    profile = json.loads(path.read_text(encoding="utf-8-sig"))
    aliases: dict[str, str] = {}
    for build in profile["builds"]:
        dated = build.get("date") is not None
        template = profile.get("naming", {}).get("dated" if dated else "undated",
            "{game} ({date}, {platform} - {kind})" if dated else "{game} ({platform} - {kind})")
        name = template
        for field in ("game", "date", "platform", "kind"):
            name = name.replace("{" + field + "}", build.get(field) or "")
        name = ''.join('_' if ord(c) < 32 or 127 <= ord(c) <= 159 or c in '\\/:*?"<>|' else c for c in name).rstrip('. ')
        variant = build.get("variant")
        if variant:
            if (not variant[0].isascii() or not variant[0].isalnum()
                    or not variant[-1].isascii() or not variant[-1].isalnum()
                    or any(not c.isascii() or not (c.isalnum() or c in '._-') for c in variant)):
                raise ValueError("Invalid corpus build variant")
            name = name[:-1] + '; ' + variant + ')' if name.endswith(')') else name + ' (' + variant + ')'
        _valid_name(name)
        for previous in [name, *build.get("previousNames", [])]:
            key = _valid_name(previous).casefold()
            if key in aliases and aliases[key] != name:
                raise ValueError("Ambiguous corpus build alias: " + previous)
            aliases[key] = name
    return aliases


def resolve_build_name(build_name: str, profile_path: Path | None = None) -> str:
    """Map previousNames to the current name, preserving legacy names without a profile.

    NEVERSOFT_CORPUS_PROFILE may override the sibling CorpusTool private profile.
    """
    _valid_name(build_name)
    profile = Path(profile_path) if profile_path is not None else Path(os.environ.get(
        "NEVERSOFT_CORPUS_PROFILE", REPO_ROOT.parent / "CorpusTool/profiles/NeversoftMultitool.json"))
    if not profile.is_file():
        return build_name
    stat = profile.stat()
    return _profile_aliases(profile, stat.st_mtime_ns, stat.st_size).get(build_name.casefold(), build_name)


def find_builds_root() -> Path:
    """Return the repository's Sample/Builds directory."""
    return SAMPLE_BUILDS


@lru_cache(maxsize=None)
def _index(build_name: str) -> dict[str, Path]:
    """One-time recursive scan keyed by lower-case file name. Last wins on duplicates."""
    root = build_dir(build_name)
    if not root.is_dir():
        return {}
    return {p.name.lower(): p for p in root.rglob("*") if p.is_file()}


def find(build_name: str, file_name: str) -> Path | None:
    """Find a file by its bare name inside Sample/Builds/{build_name}/. Returns None if absent."""
    return _index(build_name).get(file_name.lower())


def find_all(build_name: str, glob_pattern: str) -> list[Path]:
    """Return all files matching glob_pattern (rglob) under Sample/Builds/{build_name}/."""
    root = build_dir(build_name)
    if not root.is_dir():
        return []
    return sorted(root.rglob(glob_pattern))


def build_dir(build_name: str) -> Path:
    """Prefer the profile's current name; tolerate a directory still awaiting rename."""
    canonical = SAMPLE_BUILDS / resolve_build_name(build_name)
    legacy = SAMPLE_BUILDS / build_name
    return legacy if not canonical.is_dir() and legacy.is_dir() else canonical


# Mobile (J2ME / N-Gage / Zodiac) packages. A build directory holds the game's files and nothing
# else, so the package itself lives in the shared media root, in the directory named after the
# build: ../Media/<build>/<original file name>. Sample/Builds/mobile-catalog.json maps each
# package SHA-256 to its build. Trees the retired importer produced kept the package beside
# Contents/ as original.jar or original.zip; that layout is still understood.

MOBILE_CATALOG = SAMPLE_BUILDS / "mobile-catalog.json"


def gbc_rom(build_or_title: str) -> Path:
    """The cartridge ROM of a Game Boy Color build (each holds exactly one, under its ZIP's own name).

    Accepts a build name, one of its previousNames, or just the game's title
    (e.g. "Tony Hawk's Pro Skater 2"), which resolves to that title's GBC build.
    """
    roms = find_all(build_or_title, "*.gbc")
    if not roms and SAMPLE_BUILDS.is_dir():
        matches = sorted(d for d in SAMPLE_BUILDS.iterdir()
                         if d.is_dir() and d.name.startswith(build_or_title + " (") and ", GBC - " in d.name)
        if len(matches) == 1:
            roms = sorted(matches[0].rglob("*.gbc"))
    if len(roms) != 1:
        raise SystemExit(f"expected exactly one .gbc for {build_or_title!r}, found {len(roms)}")
    return roms[0]


def package_in(build_directory: Path, *, builds_root: Path | None = None) -> Path:
    """The original package, retaining an explicit catalogue's build-root authority.

    Legacy originals are preferred. Otherwise the supplied builds_root selects its
    sibling Media tree; ordinary callers retain the repository's Sample/Builds root.
    """
    build_directory = Path(build_directory)
    for legacy in ("original.jar", "original.zip"):
        if (build_directory / legacy).is_file():
            return build_directory / legacy
    source_root = SAMPLE_BUILDS if builds_root is None else Path(builds_root).resolve()
    media = source_root.parent.parent.parent / "Media" / build_directory.name
    if media.is_dir():
        packages = [p for p in media.iterdir() if p.is_file() and p.suffix.lower() in (".jar", ".zip")]
        if len(packages) == 1:
            return packages[0]
    return build_directory / "original.jar"


@lru_cache(maxsize=1)
def _mobile_catalog() -> dict:
    return json.loads(MOBILE_CATALOG.read_text(encoding="utf-8-sig")) if MOBILE_CATALOG.is_file() else {"variants": []}


def mobile_package(sha256: str) -> Path:
    """The package file with this SHA-256; a path that does not exist when it is not in the corpus."""
    for variant in _mobile_catalog()["variants"]:
        if variant.get("sha256") == sha256 and variant.get("outputPath"):
            return package_in(SAMPLE_BUILDS / variant["outputPath"])
    return SAMPLE_BUILDS / "missing-mobile-package" / sha256


def mobile_packages(title_id: str) -> list[tuple[str, Path]]:
    """Every imported package of one catalogued title (e.g. 'thp8-j2me') as (sha256, path), by hash."""
    rows = [v for v in _mobile_catalog()["variants"]
            if v.get("status") == "imported" and (v.get("title") or {}).get("id") == title_id]
    return [(v["sha256"], package_in(SAMPLE_BUILDS / v["outputPath"])) for v in sorted(rows, key=lambda v: v["sha256"])]


def mobile_package_sources(title_id: str = "thdj-j2me", legacy_root: Path | None = None) -> list[tuple[str, Path, Path]]:
    """Return (expected SHA-256, original package, Contents root) for one explicit source mode.

    A supplied legacy_root retains the old */original.jar layout and hash-directory identity;
    otherwise title_id selects imported catalogue rows, whose outputPath owns the Contents tree.
    Package bytes/hash/member validation remains the caller's responsibility.
    """
    if legacy_root is not None:
        return [(p.parent.name, p, p.parent / "Contents")
                for p in sorted(Path(legacy_root).glob("*/original.jar"))]
    rows = [v for v in _mobile_catalog()["variants"]
            if v.get("status") == "imported" and (v.get("title") or {}).get("id") == title_id]
    return [(v["sha256"], package_in(SAMPLE_BUILDS / v["outputPath"]),
             SAMPLE_BUILDS / v["outputPath"] / "Contents")
            for v in sorted(rows, key=lambda v: v["sha256"])]
