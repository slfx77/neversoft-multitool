# THPS1 group 0 and THPS2 kind 1 Texture append

The common Texture catalog appends six source-bound previews. THPS1 adds
initializer 4's four gameplay indicator frames; THPS2 adds the two separately
owned kind-1 widgets. Existing sprite and bitmap catalogs retain their native
selectors. The dedicated generic CLI exposes these same families with their
source and setup metadata.

| Title | Texture index | Native identity | Facade context | Source kind |
| --- | --- | --- | --- | --- |
| THPS1 | 441–444 | Group 0, frames 7, 8, 9, 10 | 7 | `source-bound-group0-sprite` |
| THPS2 | 5,382–5,383 | Kind 1, frames 40, 39 in creator order | 66 | `source-bound-kind1-widget` |

THPS1 names are `sprites/generic/group_0/template_04/frame_NNN`; THPS2 names
are `sprites/generic/group_1/frame_NNN`. Each entry retains its native frame
in both frame fields. Fixed palettes leave clothing null. Facade contexts are
local identities, distinct from native group/kind selectors and CLI contexts.

For signed source bounds `(left, top)`, the facade retains minimum OAM offsets
`(left, top)`, pixel origins `(left-8, top-16)`, and original OAM object anchors
`(8-left, 16-top)`. Source geometry instead places its origin at `(-left, -top)`.
The complete source box is normalized for preview without assigning a scene
position or executing a controller. All six frames have nonempty geometry.

The THPS1 palette projection owns only slot 7, with explicit zero-filled unused
slots. THPS2 widgets retain their full fixed palette. THPS1 has six retained
frame-8 observations; its other three frames are source-only. THPS2 kind 1
has original-instruction and source-derived raster evidence with no native
framebuffer claim. See `THPS1-GENERIC-ART.md` and `THPS2-KIND1-WIDGETS.md`.

## Independent reference preservation

The complete prior successful references and their input goldens are preserved
in `TestOutput/gbc-integration/reference-before-generic-expansion-5823`.
That snapshot covers the prior THPS1 441-entry and THPS2 5,382-entry references,
including their completed direct, folder and archive runs. Historical binaries,
outputs and prior reference snapshots remain unchanged.

`make_gbc_texture_reference.py --title 1` and `--title 2` append hashes from
the two new portable source fixtures. They consume no application output and
do not rerender the old Python sprites. The durable report
`TestOutput/gbc-integration/generic-expansion-reference-append.json` records
exact equality of every field of the old 441 and 5,382 entries. The new active
references and corresponding portable Texture goldens are byte-identical.

| Reference | Images | Backgrounds | Sprites | Pixels | Bytes | SHA256 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| THPS1 | 445 | 55 | 390 | 2,352,000 | 284,259 | `eea6b7db140b22b6d3ba1d707576b3f994bf5445e82eb7d8aaeb82ceb286b453` |
| THPS2 | 5,384 | 37 | 5,347 | 6,256,013 | 3,389,736 | `ef92b66a11a983472a117438aea04a9d692f7271e23cc4d5de9e3ef3f5754d77` |

The appended frames contribute 1,280 and 384 pixels respectively. THPS1's
previous extra-scrolling bitmaps stay at texture indices 438–440, followed by
the four new sprites. Both the Windows oracle and independent PNG verifier
retain this order while accepting historical references without the new suffix.
THPS2's previous 70 generic entries, including 13 transparent empty previews,
retain their positions and metadata.

`GbcGenericTextureAppendTests` has two focused cases for all six native frame
identities, source kinds, fixed palette contexts, coordinate conversions,
independent rasters, snapshot ownership and cancellation. The existing complete
catalog tests cover every old and new field and pixel. The coordinated checks
passed all 40 focused cases cumulatively, with no skips; the product code was
unchanged by the three assertion-string corrections exercised in the final
rerun. Current binaries, fixtures and references remain frozen for actual
exports. Both Windows runs passed as recorded below.

## Coordinated Windows commands

The production batch exporter has no index selector, so the authorized route
check exports the complete catalog through direct, folder and synthetic-JAR
routes. Expected totals are 17,487 PNGs and 25,824,039 pixels over six routes.
THPS1 contributes 445 PNGs, 2,352,000 pixels and 390 anchors per route; THPS2
contributes 5,384 PNGs, 6,256,013 pixels, 5,334 anchors and 13 empty previews.

The root agent built the application and oracle in fresh artifact directories
and executed both preserving wrapper commands below. These commands document
completed runs; their artifact, output and record paths must not be overwritten.

```powershell
dotnet build tools/research/gbc/windows-texture-route-oracle/GbcUiRouteOracle.csproj --artifacts-path TestOutput/gbc-generic-expansion-oracle-build -m:1 -p:UseSharedCompilation=false -p:RunAnalyzers=false
```

The completed Windows application DLL SHA256 is
`833de90e90c986ce3e029adfa3bc253a8afe94df70f930bc782ecc09ce17ba03`;
the oracle DLL SHA256 is
`5b9a0938d856ac02274e6bdb93c55e58d88e9c696e51cce3d7be085df4e8f4ed`.

```powershell
python -B tools/research/gbc/run_gbc_texture_route_check.py --application TestOutput/gbc-generic-expansion-windows-build/bin/NeversoftMultitool/debug_net10.0-windows10.0.19041.0_win-x64/NeversoftMultitool.dll --oracle TestOutput/gbc-generic-expansion-oracle-build/bin/GbcUiRouteOracle/debug/GbcUiRouteOracle.dll --rom "Sample/Builds/Tony Hawk's Pro Skater (GBC - Variants)/Variants/a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c/game.gbc" --reference TestOutput/gbc-integration/GbcThps1Textures.json --archive TestOutput/gbc-integration/thps1-level-archive-fixture.jar --output TestOutput/gbc-integration/windows-thps1-generic-expansion-01 --record TestOutput/gbc-integration/windows-image-runs/thps1-generic-expansion-01.json

python -B tools/research/gbc/run_gbc_texture_route_check.py --application TestOutput/gbc-generic-expansion-windows-build/bin/NeversoftMultitool/debug_net10.0-windows10.0.19041.0_win-x64/NeversoftMultitool.dll --oracle TestOutput/gbc-generic-expansion-oracle-build/bin/GbcUiRouteOracle/debug/GbcUiRouteOracle.dll --rom "Sample/Builds/Tony Hawk's Pro Skater 2 (GBC - Variants)/Variants/9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3/game.gbc" --reference TestOutput/gbc-integration/GbcThps2Textures.json --archive TestOutput/gbc-integration/thps2-texture-archive-fixture.jar --output TestOutput/gbc-integration/windows-thps2-generic-expansion-01 --record TestOutput/gbc-integration/windows-image-runs/thps2-generic-expansion-01.json
```

The preserving runner records exact application/oracle/ROM/reference/archive
hashes, the executed command and the verifier hash, checks all originals after
export, and verifies decoded RGBA independently. These route checks add no
native emulator evidence.

Both runs passed with all original inputs unchanged. THPS1 completed in
**18.409 seconds**, verifying **1,335 PNGs / 7,056,000 pixels**; its independent
PNG report SHA256 is
`3d9e822db0d135ed1f9f72fb5c484bc8359b96f9302d07931730a3dc24f9079b`.
THPS2 completed in **192.237 seconds**, verifying
**16,152 PNGs / 18,768,039 pixels**; its independent PNG report SHA256 is
`eff98594bd038a7b44f7554b5352cac48968cd2ca4e0979315cb17d318341879`.
The records in `windows-image-runs` preserve exact commands and input hashes.
