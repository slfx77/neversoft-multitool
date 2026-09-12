# THPS2 generic sprite Texture append

The common Texture catalog appends 70 source-bound previews after the existing
5,312 images. It reuses `GbcThps2GenericSpriteCatalog`; the skater-only sprite
catalog, existing bitmap catalog and `gbc-sprites` selectors remain unchanged.
The separate `gbc-generic-sprites` command exposes all 200 palette contexts.

| Texture indices | Source frames | Context indices | Palette |
| --- | --- | --- | --- |
| 5,312–5,316 | 3, 4, 6, 7, 8 | 52 | Fixed menu palette; clothing field null |
| 5,317–5,381 | 0, 1, 9, 10, 11 per character | 53–65 for characters 0–12 | Clothing 0 |

Frame and source-frame fields retain the native generic frame ID. Names use
`sprites/generic/menu/frame_NNN` or
`sprites/generic/hud/character_NN/clothing_0/frame_NNN`. The context numbers are
facade identities following the existing 52 skater contexts; they are not new
native object kinds or the dedicated CLI's dense 200-context selectors.

For nonempty bounds `(left, top)`, the facade preserves minimum OAM offsets
`(left, top)`, pixel origin `(left - 8, top - 16)`, and original OAM object
anchor `(8 - left, 16 - top)`. The generic catalog's source-geometry origin
`(-left, -top)` is a distinct coordinate. Normalization retains the complete
source box without claiming a game position or controller visibility.

Each character's frame 1 is empty. All six facade offset/anchor fields are
null, the source kind is `source-bound-empty-generic-sprite`, and its coordinate
policy explicitly describes an artificial transparent 1×1 preview with no
geometry or placement. The other 57 append entries use
`source-bound-generic-sprite` and retain their anchors.

## Independent reference and checks

`make_gbc_texture_reference.py --title 2` uses the existing bitmap/skater hashes
and the original-code/source-derived generic fixture. It does not rerender the
old Python sprites or consume application output. The combined active reference
and portable Core golden are identical **3,388,436-byte** files with SHA256
`5ba65624ec462099f1d866318ece738fea022c4d03956c03248ccd5611aebae7`.
They contain **5,382 images**, **5,345 sprite previews**, and **6,255,629 pixels**.
The append contributes **18,189 pixels**, including the 13 transparent pixels.

`TestOutput/gbc-integration/thps2-generic-reference-append.json` records exact
equality of all fields in the old 5,312 entries against both preserved reference
versions. Those versions and their respective input chains are retained in
`TestOutput/gbc-integration/reference-thps2-before-generic-5312`. The historical
Windows reference remains in `reference-baseline-9151`; neither historical run
nor prior binary was replaced. The live reference before this append retained
an earlier sprite metadata hash; its matching input was recovered from the
retained `frame-program-metadata-correction` directory. Its entry values were
already identical to the current Core golden.

The focused `GbcThps2GenericTextureTests` fact checks all 70 source-derived
rasters, append order, palette selection, anchor conversions, empty geometry,
input snapshot ownership, and cancellation. The existing combined-catalog
theory checks every old and new field/pixel and the title probe's updated label.
The coordinated build and **19 focused cases passed**, as did the actual
generic-sprite CLI export. The Windows run below also passed. These route
checks add no native framebuffer evidence.

## Coordinated Windows run

The actual production batch exporter exposes the complete catalog without an
index selector. The authorized route check therefore exports all 5,382 images
through each of direct-file, folder and synthetic-JAR routes. Expected totals
are **16,146 PNGs** and **18,766,887 pixels**. Each route checks all facade and
row metadata, **5,332 sprite anchors**, and **13 empty previews**.

Actual run `windows-image-runs/thps2-generic-01.json` completed **PASS** in
**188.204 seconds**, writing those exact counts through all three routes.
Original inputs remained unchanged. The independent PNG report is
`windows-thps2-generic-01/png-verification.json`, SHA256
`5a832e30a392e7b72e75e277f597f0b30f25be9a00f78c9c1a74cfca5b7e2e49`.
The verified Windows application DLL SHA256 is
`ad0aad9227b2995158dcc315cc6f66ebf4df8ef7af3322698a3235b594f986f8`.
The artifact directories and these completed outputs remain immutable. Use
other artifact directories and fresh output/record names for any later run.

The completed run used this oracle build after the Windows application build
in `TestOutput/gbc-generic-windows-build`. These commands document the completed
run; their artifact and output paths must not be overwritten:

```powershell
dotnet build tools/research/gbc/windows-texture-route-oracle/GbcUiRouteOracle.csproj --artifacts-path TestOutput/gbc-generic-oracle-build -m:1 -p:UseSharedCompilation=false -p:RunAnalyzers=false
```

The preserving wrapper command was:

```powershell
python -B tools/research/gbc/run_gbc_texture_route_check.py --application TestOutput/gbc-generic-windows-build/bin/NeversoftMultitool/debug_net10.0-windows10.0.19041.0_win-x64/NeversoftMultitool.dll --oracle TestOutput/gbc-generic-oracle-build/bin/GbcUiRouteOracle/debug/GbcUiRouteOracle.dll --rom "Sample/Builds/Tony Hawk's Pro Skater 2 (GBC - Variants)/Variants/9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3/game.gbc" --reference TestOutput/gbc-integration/GbcThps2Textures.json --archive TestOutput/gbc-integration/thps2-texture-archive-fixture.jar --output TestOutput/gbc-integration/windows-thps2-generic-01 --record TestOutput/gbc-integration/windows-image-runs/thps2-generic-01.json
```

The wrapper records exact commands and immutable input hashes, and invokes the
independent PNG verifier. The verifier's nullable-anchor calculation remains
compatible with retained earlier references in which every sprite had an
anchor; absent historical empty-preview counters default to zero.
