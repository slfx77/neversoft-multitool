# GBC cartridge imports

> Preserves the scope and history of `tools/corpus/SampleGenerator/GBC.md`. That importer was
> retired on 2026-09-21. CorpusTool's profile declares ordinary GBC builds, each with its ROM
> extracted under the ZIP member's name and the ZIP retained as media. The former importer's
> behaviour and validation results below are historical; this document does not establish
> current corpus integrity or decoder completion.

The GBC route imported the official Game Boy Color versions of Tony Hawk's Pro
Skater, Pro Skater 2, and Pro Skater 3, one `--gbc-archive` argument per source
ZIP, suspected duplicates included. It preserved complete cartridges and their
original ZIP packaging for decoder research. Import success does not establish
bitmap, scene, animation, collision, or audio export support.

## Layout and provenance

CorpusTool's recorded layout transition is dated 2026-09-22. The current private profile
declares each cartridge as an ordinary build containing the ROM extracted under the ZIP
member's name, with the ZIP as the build's media in the shared media root. This is the declared
layout, not a new verification of the files on disk.

```text
Sample/Builds/Tony Hawk's Pro Skater (2000-3, GBC - Final)/
  Tony Hawk's Pro Skater (USA, Europe).gbc
../Media/Tony Hawk's Pro Skater (2000-3, GBC - Final)/
  Tony Hawk's Pro Skater (USA, Europe).zip
```

Tests take the ROM from `TestPaths.FindGbcRom(build)`; Python tools use
`tools/common/sample_paths.py` (`gbc_rom`, which also accepts a plain game title).

The retired importer instead kept `gbc-catalog.json`, `gbc-catalog.md`, a per-build
`gbc-index.json`, a `variant.json`, a second copy of each source ZIP, and the ROM renamed to
`game.gbc` under `Variants/<ROM sha256>/`. The private metadata receipt
`CorpusTool/local/reports/NEVERSOFT_GBC_IMPORTER_PROVENANCE_2026-09-22.json` retains the old
catalog, per-build indexes and variant metadata, including cartridge headers, recorded source
paths and ZIP/member identities. It contains metadata, not the ROM or ZIP payload bytes.
Those payloads belong to the corpus/media layout; their current hashes were not rechecked
for this source-retirement checkpoint.

ROM SHA-256 identifies the cartridge; the ZIP's SHA-256 identifies its packaging. No release
date is inferred from the ZIP timestamp or filename; a build's date comes from the profile.

The ZIP is the regeneration source: historical external source paths need not remain
available if the declared media remains intact. Regeneration and its preservation checks
are separate operations and were not run for this checkpoint.

## Validation and bounds (the retired importer)

Each ZIP must contain exactly one `.gbc` member. The importer verifies complete
member names, sizes, CRCs, archive expansion bounds and path collisions, then
checks the cartridge logo, CGB flag, declared exact ROM length, header checksum,
global checksum, title/manufacturer identity, and Activision licensee fields.
Malformed inputs reject the whole requested import before publishing its files.

The importer holds current source files open for reading and materializes the
complete output plan for both roots before its first publication. Output paths
must remain beneath their configured roots; reparse traversal, existing file vs
directory conflicts, source aliases, and conflicting immutable artifacts are
rejected. Publication uses per-file temporary siblings and replacement. It is
not an all-files rollback transaction for a later filesystem failure.

Bounds include 16 MiB per ZIP, 128 MiB for the supplied ZIP batch, 256 entries and
16 MiB expansion per ZIP, 8 MiB per ROM, 256 MiB of retained package/ROM data, and
a 256 MiB complete two-root publication plan. Existing catalogs are limited to
4 MiB, 128 variants, 128 merged packages, 32 package references per variant, and
1,024 merged source paths per package.

The importer's media-free self-tests covered ZIP-vs-ROM deduplication, verbatim originals,
idempotence, incremental aliases, partial imports, missing-cache recovery,
malformed existing catalogs, header failures, unsafe ZIP paths, and a late
destination conflict across both output roots.

## Supplied corpus

The retained catalog metadata records five supplied paths, three unique ZIPs and three
distinct cartridges. The former document recorded both THPS2 ZIP paths and both THPS3 ZIP
paths as byte-identical, and reported that validation compared every published cartridge
and package against its input while leaving the five source archives unchanged. Its cited
`TestOutput/gbc-integration/actual-import/validation.json` is not present in this checkout.
These are historical recorded results, not a newly reproduced integrity check.

| Cartridge | ROM bytes | 16 KiB banks | SHA-256 |
|---|---:|---:|---|
| THPS | 1,048,576 | 64 | `a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c` |
| THPS2 | 2,097,152 | 128 | `9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3` |
| THPS3 | 1,048,576 | 64 | `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec` |

The ongoing source-format investigation is under
[`tools/research/gbc`](../../tools/research/gbc/README.md), including an isolated
[BizHawk Lua workflow](../../tools/research/gbc/BIZHAWK.md).
