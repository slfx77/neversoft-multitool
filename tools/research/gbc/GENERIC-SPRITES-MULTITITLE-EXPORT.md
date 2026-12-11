# THPS1/2 generic sprite exports

`gbc-generic-sprites` exports the source-owned generic assets from either
verified THPS1 or THPS2 GBC cartridge. It accepts an optional `--context` and
`--output` directory. Omitting the context exports every supported context for
that title. The earlier [200-context THPS2 export](THPS2-GENERIC-SPRITE-EXPORT.md)
and its validator, golden and actual artifacts remain historical evidence.

| Cartridge | Contexts | Source identity | Complete export | Selected export |
|---|---|---|---|---|
| THPS1 | 0–3 | Group 0, frames 7–10 | 70 files | 58 files |
| THPS2 | 0–199 | Existing kind-0 menu/HUD contexts, unchanged order | 934 files including the widgets | 130 files |
| THPS2 | 200, 201 | Kind 1, frames 40, 39 in creator order | Included above | 130 files |

THPS1 uses SHA256
`a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c`;
THPS2 uses
`9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3`.
Other cartridge identities and context indices reject.

## Export contract

Every context contains `palette-rgb555.bin`, `tile-upload.bin`,
`normalized-oam.bin` and `sprite.png`. Every export also retains all original
source ranges for its title, even when selecting one context. Sources are
deduplicated by physical offset and length, then ordered by offset and length:
**53 ranges / 1,710 bytes** for THPS1 and **125 ranges / 3,126 bytes** for THPS2.
The source path format remains `sources/rom-BB-AAAA-LENGTH.bin`.

`gbc-generic-sprites-manifest.json` retains schema version 1 and the existing
context fields, adding nullable `nativeGroup` and `nativeKind`. THPS1 sets
`nativeGroup = 0`; THPS2 sets `nativeKind = 0` or `1`. Family names are
`SourceEffect`, `MenuIcons`, `GameplayHud` and `MenuWidgets`. Native frame IDs
remain separate from sequential export context IDs. Character and clothing
selectors are null for the fixed-palette effect, menu and widget contexts.

The THPS1 manifest catalog contains its four frames, source evidence,
initializer and frame-program owners, five setup contexts, complete tile
upload and palette owner. THPS2 retains its existing catalog fields and adds
the complete widget catalog under `catalog.widgets`. The latter separates
initializer-owned object fields and authored UI coordinates from normalized
preview placement; it does not export a fabricated complete initializer state.

Output is bounded to 8 MiB and 2,048 files. All destinations, original aliases,
file/directory conflicts and aggregate bounds are checked before publication;
individual files use the existing transactional writer. Original cartridge
and adjacent source files remain protected.

## Artwork and evidence boundaries

The THPS1 effect uses initializer 4, frame program 13 and transfer 5's complete
320-byte upload at VRAM bank 0, `84C0`. Its four source crops are 16×16, 16×16,
16×16 and 32×16. Only OBJ palette slot 7 is source-owned: the exported 64-byte
palette projects that eight-byte slot and fills unused slots with zero. Those
unused bytes do not claim a complete game palette or a current fade state.
The initializer begins with draw enable clear; source waits, visibility
changes, sounds, allocation and controller timing are separate from previews.

The retained THPS1 fixture proves five original calls / 754 instructions and
four independent rasters, totaling **1,280 pixels / 818 opaque pixels**. Six
retained native observations cover **frame 8 only**, including 984 opaque
pixels; frames 7, 9 and 10 have source-derived raster evidence. The export
does not claim a native framebuffer for any normalized preview.

The two THPS2 widgets use fixed OBJ palette 22 and complete uploads 55 / 87.
Their source crops are 16×16 and 8×16. Frame 39 consumes the final 32 bytes of
upload 87; the full 96-byte upload and consumed subrange both remain owners.
The widget fixture proves two original helper calls / 321 instructions and
**384 pixels / 182 opaque pixels**, with no native calls. Authored object
positions remain distinct from OAM preview placement `(8,16)`. Global draw
gates, fades, later UI positions and natural screen timing remain external.

The earlier ten THPS2 frames and all 200 palette contexts retain their exact
source, normalized OAM and raster expectations. Adding the widget pair gives
**202 contexts / 48,551 pixels / 9,909 opaque pixels**. Empty kind-0 geometry
retains zero source bounds and an explicitly artificial transparent 1×1 image.

## Validation

`validate_gbc_generic_sprites_cli.py` imports the unchanged independent
200-context reference and adds separate THPS1 and widget fixture readers. It
checks every original range against its cartridge, independently rebuilds
normalized OAM and source rasters, and derives complete manifest expectations
from those frozen fixtures. It does not use compiled pixels as an oracle or
rerun original instructions or an emulator.

The retained reference-only check passes for all **206 contexts**. Report:
`TestOutput/gbc-generic-multititle-validator-reference-01/verification.json`,
SHA256 `e7c65ac5233528d41e82a3bce33a415f92667717fbe87f41470ec4e12a6f10a3`.
The original cartridges, all three golden/reference pairs and verifier inputs
retain their exact bytes, hash and modification time.

The actual verifier checks default exports and selected contexts
0, 1, 3 for THPS1 and 0, 2, 39, 78, 199, 200, 201 for THPS2: twelve positive
exports. Both titles also exercise negative and one-past-end indices plus an
existing original-file alias at the manifest destination: six rejections.
It compares every source/raw file, decoded PNG pixel, context field, full
catalog owner and artifact hash/size, including unused OAM tails and palette
projection bytes.

The coordinated build passes with zero warnings/errors. All **40 focused
checks pass**, including a targeted rerun of three assertions corrected to
match the final policy wording. The production executable is pinned to SHA256
`69f7df3bdba5c79a3f17a9126b240c0e8090351b20b384324cb66e40b39ba50e`.

All **12 actual exports and six rejection cases pass**. Across the positive
runs, **216 contexts, 2,088 files, 1,877,856 bytes, 52,904 RGBA pixels and
12,229 opaque pixels** match the independent expectations. The default THPS1
export has 70 files / 74,483 bytes; default THPS2 has 934 files / 647,081 bytes.
Invalid indices publish no output directory, and both existing source-alias
destinations remain byte-identical. The actual report is
`TestOutput/gbc-generic-multititle-cli-01/verification.json`, **22,966 bytes**,
SHA256 `bea99354603d4bafa1b7a1b06e530bffff462fccd18f37342def85382e130a1c`.
Independent report review rechecked every recorded input hash, aggregate count
and preservation flag.

The adjacent `prior-200-context-regression.json` compares the prior and expanded
THPS2 exports. Independent review confirms every prior context field and all
**800 context artifacts remain byte-identical**. The only added fields in those
200 context records are `nativeGroup = null` and `nativeKind = 0`. The historical
reference-only report remains unchanged after the validator's policy-fragment
wording update; no source or raster expectations changed.

```powershell
python -B tools/research/gbc/validate_gbc_generic_sprites_cli.py --cli <immutable-cli.dll> --expected-cli-sha256 <sha256> --output TestOutput/gbc-generic-multititle-cli-new
```
