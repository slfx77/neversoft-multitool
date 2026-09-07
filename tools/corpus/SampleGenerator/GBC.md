# GBC cartridge imports

The GBC route imports the official Game Boy Color versions of Tony Hawk's Pro
Skater, Pro Skater 2, and Pro Skater 3. It preserves complete cartridges and their
original ZIP packaging for decoder research. Import success does not establish
bitmap, scene, animation, collision, or audio export support.

## Run the importer

Use one `--gbc-archive` argument per source ZIP, including suspected duplicates:

```powershell
dotnet run --project tools/corpus/SampleGenerator -- `
  --research-root TestOutput/gbc-research-cache `
  --sample-root Sample/Builds `
  --gbc-archive "C:\Users\mmc99\Downloads\Tony Hawk's Pro Skater (USA, Europe).zip" `
  --gbc-archive "C:\Users\mmc99\Downloads\Tony Hawk's Pro Skater 2 (USA, Europe) (1).zip" `
  --gbc-archive "C:\Users\mmc99\Downloads\Tony Hawk's Pro Skater 2 (USA, Europe).zip" `
  --gbc-archive "C:\Users\mmc99\Downloads\Tony Hawk's Pro Skater 3 (USA, Europe) (1).zip" `
  --gbc-archive "C:\Users\mmc99\Downloads\Tony Hawk's Pro Skater 3 (USA, Europe).zip"
```

`--gbc-archive` accepts 1–32 explicit ZIP paths. It is separate from
`--media-root`, `--mobile-root`, and `--repopulate`. Output roots can also use
`NEVERSOFT_RESEARCH_ROOT` and `NEVERSOFT_SAMPLE_ROOT`. Without an explicit research
root, configuration defaults to a `Builds` sibling of the first ZIP's parent
directory; the sample default is the repository's `Sample/Builds` directory.

`--build` matches a title name or ID (`thps-gbc`, `thps2-gbc`, `thps3-gbc`)
case-insensitively. All supplied archives are validated before filtering. The
filter selects incoming packages; already cataloged cartridges and provenance
remain in the merged catalog. Repeating the same import preserves identical
files, and importing a later duplicate path adds that alias without dropping
previous titles or variants.

## Layout and provenance

Both research and sample roots receive the same catalog and cartridge layout:

```text
gbc-catalog.json
gbc-catalog.md
Tony Hawk's Pro Skater (GBC - Variants)/
  gbc-index.json
  Variants/<full-ROM-sha256>/
    game.gbc
    variant.json
    Sources/<full-package-sha256>/original.zip
```

ROM SHA-256 identifies the cartridge variant. ZIP SHA-256 identifies its original
packaging. Byte-identical ZIP copies share one stored package and retain every
supplied source path. Different ZIPs containing the same cartridge remain as
separate packages under the same ROM variant. Different cartridge bytes remain
separate variants even when their filenames and header revision match.

`variant.json` preserves the title identity, complete 80-byte cartridge header,
decoded header fields/checksums, ROM hash/size, canonical relative paths, and each
package's hash, size, original member name, CRC32, and source paths. Source counts
are archive references across retained package provenance, so a path reused for
different package contents can remain associated with each historical package.
No release date is inferred from the ZIP timestamp or filename.

Existing root catalogs are merged after their package bytes are revalidated.
The original packages reconstruct the authoritative ROM and header metadata.
Missing cached originals can be recovered from an identical verified copy in the
other root. Existing conflicting ROM/package bytes cause the import to fail;
they are not replaced with a different artifact. Historical external source
paths need not remain available because the preserved ZIP supplies the evidence.

## Validation and bounds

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

Run the repository's media-free importer checks with:

```powershell
dotnet run --project tools/corpus/SampleGenerator -- --self-test
```

The focused GBC cases cover ZIP-vs-ROM deduplication, verbatim originals,
idempotence, incremental aliases, partial imports, missing-cache recovery,
malformed existing catalogs, header failures, unsafe ZIP paths, and a late
destination conflict across both output roots.

## Supplied corpus

The actual five supplied paths imported as three unique ZIPs and three distinct
cartridges. Both THPS2 ZIP paths are byte-identical; both THPS3 ZIP paths are
byte-identical. Validation compared every published cartridge and original
package with its input and confirmed that all five source archives stayed
unchanged (`TestOutput/gbc-integration/actual-import/validation.json`).

| Cartridge | ROM bytes | 16 KiB banks | SHA-256 |
|---|---:|---:|---|
| THPS | 1,048,576 | 64 | `a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c` |
| THPS2 | 2,097,152 | 128 | `9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3` |
| THPS3 | 1,048,576 | 64 | `1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec` |

The ongoing source-format investigation is under
[`tools/research/gbc`](../../research/gbc/README.md), including an isolated
[BizHawk Lua workflow](../../research/gbc/BIZHAWK.md).
