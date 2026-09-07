# GBC Texture catalog

The Texture route presents the complete verified bitmap prefix followed by
isolated source sprite frames. It retains each title's source context and frame
identity, authored canvas extent, hardware OAM offsets and object anchor.

| Cartridge | Bitmap prefix | Default sprite frames | Total images | RGBA pixels |
| --- | ---: | ---: | ---: | ---: |
| THPS1 | 52 | 386 | 438 | 1,564,288 |
| THPS2 | 37 | 5,275 | 5,312 | 6,237,440 |
| THPS3 | 12 | 3,389 | 3,401 | 2,886,064 |

THPS1 and THPS2 use clothing/appearance selector 0. THPS3 uses each group's
source palette and has a null clothing selector. Its optional player palette
selectors are separate title-catalog variants. Inspection-only source groups
remain in title catalogs and source-preserving CLI exports. Animation scheduling,
whole-scene composition, world placement and unverified graphics are outside
this image list. The source catalogs document the narrower native evidence and
reachability limits for each context.

`GbcTextureCatalog` owns immutable bitmap and sprite catalogs behind one image
index. `GbcTextureSourceCache` keeps one successful snapshot per `AssetSource`
identity, released when that source is no longer referenced. Each new scan gets
new source objects. Failed or cancelled initialization does not poison retries.
Preview uses the snapshot; export checks the held source cartridge (or archived
cartridge bytes) against its hash before publishing.

`GbcTextureOutput` keeps the cartridge suffix and verified title identity, for
example `game.gbc-images/thps-gbc` and `game.gbc-images/thps2-gbc`. Different titles
with the same flattened source basename therefore have disjoint output paths. Backgrounds
use `bitmaps/screen_NN.png`; isolated frames use named source-context folders
under `sprites`. It preflights all destinations and original/adjacent source
aliases, materializes the complete PNG batch within 32 MiB, then publishes via
the shared transactional output writer. Existing bitmap-only Core catalogs,
CLI commands, output helper and their independent tests remain available.

`make_gbc_texture_reference.py` combines the existing independent ROM/Python/native
goldens. It preserves their bitmap prefix and exact sprite metadata; no C# output
is consumed. New `GbcTextureCatalogTests` cover all default pixels and metadata,
source snapshot reuse, bounded selectors, cancellation, full THPS1 PNG output,
final-path conflicts and protected-source aliases. The Windows route oracle
checks direct files, a private folder copy and an optional archive fixture against
the same independent reference. It also verifies actual changed-source export
rejection using only the private copy. `validate_bitmap_texture_export.py` then
decodes every actual PNG against the original independent reference and checks
exact path membership and reference-source hashes.

The coordinated application build and 61 focused new/changed integration tests
passed. All three titles passed actual Windows direct/folder/archive routes:

| Cartridge | PNGs across three routes | Independently checked pixels |
| --- | ---: | ---: |
| THPS1 | 1,314 | 4,692,864 |
| THPS2 | 15,936 | 18,712,320 |
| THPS3 | 10,203 | 8,658,192 |
| Total | 27,453 | 32,063,376 |

Every route preserved its complete bitmap prefix and source sprite IDs/anchors;
576,513 facade fields and 329,436 child-row fields matched. Cache identity,
preview cancellation, changed-private-source rejection, distinct title output
paths and six invalid archive candidates also passed. Original cartridges,
archives, compiled application/harness and references kept their recorded hashes.
Reports are under `TestOutput/gbc-integration/windows-thpsN-images-01`, with exact
commands and input hashes in `windows-image-runs/thpsN.json`.

`reference-baseline-9151` preserves byte-exact references and their complete
input-golden chain before future catalog promotion. To verify retained PNGs
after those live goldens change, pass
`--snapshot TestOutput/gbc-integration/reference-baseline-9151` to the PNG verifier.
This keeps the historical report's original reference identity and hash.
Retained bitmap-only Windows reports still use their original schema and remain
verifiable.
