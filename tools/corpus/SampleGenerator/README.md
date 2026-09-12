# SampleGenerator

> **Status 2026-09-09:** the configured-media route (`--media-root`, the `Builds` tuple array in
> `SampleGeneratorConfig.cs`, disc extraction, MSI expansion) is superseded by the sibling **CorpusTool**
> repo driven by `tools/corpus/corpus.json` (see `CLAUDE.md`, "Sample Data"). This generator remains only
> for the `--mobile-root` and `--gbc-archive` import routes until they become CorpusTool `variantSet`
> importers, and for its MSI expander until that is ported to `tools/corpus/expand-msi.ps1`. Do not add
> console/PC builds here; add them to `corpus.json`.

`SampleGenerator` imports the mobile (J2ME / N-Gage / Zodiac) and Game Boy Color parts of the repository's ignored `Sample/Builds` corpus from private collections, and renames Project 8 PS3's hash-named `.CHK` files for CorpusTool. It caches extracted packages in a separate research tree and mirrors each accepted variant into the sample tree.

Mixed mobile collections use a separate import route described below. This organizes original packages and their contents for research; it does not add mobile asset decoders to the application.

GBC cartridge ZIPs use repeatable `--gbc-archive` arguments. This route preserves
the source ZIPs, deduplicates exact cartridge bytes, and maintains an incremental
catalog in both output roots. See [GBC.md](GBC.md) for usage, scope, and validation.

## Configuration

The mobile route uses its collection root and the GBC route explicit ZIP paths. Pass output
paths on the command line or use the corresponding environment variables:

| Command-line option | Environment variable | Purpose |
| --- | --- | --- |
| `--research-root <path>` | `NEVERSOFT_RESEARCH_ROOT` | Cached extracted packages. Defaults to a `Builds` sibling of the collection root. |
| `--sample-root <path>` | `NEVERSOFT_SAMPLE_ROOT` | Generated sample tree. Defaults to `Sample/Builds` in this repository. |

Every recursive deletion is rejected unless its target is a strict descendant of the configured
research or sample root; overlapping roots and reparse points are also rejected, and every
mirrored destination is canonicalized and must remain a strict descendant of its output
directory. Run the focused checks with `dotnet run --project tools/corpus/SampleGenerator -- --self-test`.

`--p8-chk-rename <build directory>` renames Project 8 PS3's hash-named `*.CHK` files to their
re-hash-proven real names in place (`P8Ps3ChkNames`); CorpusTool runs it as that build's
`nsChkRename` post-expand step. Building requires the .NET 10 SDK.

## Mobile collections

Pass `--mobile-root` instead of `--media-root` to recursively inventory an unsorted collection of JAR/ZIP packages. The research/sample root options and environment variables work as above. Use explicit output roots to add mobile samples to an existing corpus:

```powershell
dotnet run --project tools/corpus/SampleGenerator -- --mobile-root D:\MobileCollection --research-root D:\Research\Builds
dotnet run --project tools/corpus/SampleGenerator -- --mobile-root D:\MobileCollection --research-root D:\Research\Builds --build "Underground"
```

Classification uses MIDlet attributes, entry classes, and known archive layouts. Recognized families include J2ME THPS4, Underground, Underground Level Pack, American Wasteland, Downhill Jam, Project 8, and Proving Ground, plus N-Gage THPS and Zodiac THPS4. Underground 2 is tracked as a separate missing title when not supplied. [MOBILE.md](MOBILE.md) records scope decisions and identity evidence, including the misleading Level Pack launch label.

The source tree stays read-only. Each run refreshes only the selected mobile title caches and mirrors them into the sample tree; `--repopulate` is unnecessary for this route. Output uses `<title> (<platform> - Variants)` directories without inventing build dates:

```text
mobile-catalog.json
mobile-catalog.md
Tony Hawk's Underground (J2ME - Variants)/
  mobile-index.json
  Variants/<full-package-sha256>/
    original.jar
    variant.json
    Contents/...
```

Exact SHA-256 duplicates share one package directory, with every original relative path retained in `sources`. Every byte-distinct package is preserved, including handset, locale, distributor, and declared mod variants. Original JAR manifests and member names remain available in `Contents`; `variant.json` includes parsed main manifest attributes, member extension counts, integrity status, provenance, and hashes. A second hash groups packages with the same exact member names and decompressed bytes excluding `META-INF`; these packages remain separate because manifest changes can affect runtime behavior. Filename claims such as `3D` and device names are preserved as provenance, not asserted as verified hardware requirements.

Damaged packages are copied into `Quarantine/<sha256>/` with their error recorded and no extracted contents. An import that successfully preserves and catalogs damaged packages returns success; filesystem/import failures return nonzero. ZIP validation checks CRCs, declared lengths, expansion bounds, unsafe paths, and destination collisions before extraction. Only the outer mobile package is unpacked: embedded game archives, Palm databases, Symbian executables, Java classes, and proprietary resources remain research inputs.

VERT and unofficial MeBoy wrappers are cataloged as out of scope and are not copied. Disney's Extreme Skate Adventure is in project scope but deferred from this mobile pass; its console ISO is cataloged without extraction. Unrecognized packages are listed for review. Excluded/missing entries never cause placeholder build directories. The root catalogs describe the latest scanned collection and its filter, rather than an aggregate of earlier imports.

Run `dotnet run --project tools/corpus/SampleGenerator -- --self-test` for the path, mobile identity, archive integrity, and payload comparison checks without private media.
