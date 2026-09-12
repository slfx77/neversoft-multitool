# THPS1 initializer 2 and THPS2 kind-1 menus Texture append

Sixteen source-bound previews append after the previously verified 445 THPS1
and 5,384 THPS2 images. The existing group-0 and kind-1 catalogs stay separate:
`GbcThps1Template2SpriteCatalog` owns frame 6, and
`GbcThps2Kind1MenuCatalog` owns options frames 25–37 and progress frames 41/42.

| Title | Texture indices | Native frame IDs | Context | Source kind |
| --- | --- | --- | --- | --- |
| THPS1 | 445 | Group 0, frame 6 | 8 | `source-bound-group0-sprite` |
| THPS2 | 5,384–5,396 | Kind 1, frames 25–37 | 67 | `source-bound-kind1-menu` |
| THPS2 | 5,397–5,398 | Kind 1, frames 41/42 | 68 | `source-bound-kind1-menu` |

THPS1 uses `sprites/generic/group_0/template_02/frame_006`. THPS2 uses
`sprites/generic/group_1/options/frame_NNN` or
`sprites/generic/group_1/progress/frame_NNN`. Both frame fields retain native
IDs; clothing is null for these fixed source palette contexts. Contexts are
facade identities, distinct from native groups/kinds and dedicated CLI indices.
Existing names, indices, coordinates and raster hashes stay unchanged.

All previews retain the complete signed source bounds. Minimum OAM offsets
remain `(left, top)`, pixel origins `(left-8, top-16)` and original OAM object
anchors `(8-left, 16-top)`. The source geometry origin `(-left, -top)` is a
different coordinate. The previews do not execute controller timing or infer
scene placement. THPS1 retains its 64-byte consumed upload separately from the
original 448-byte transfer; THPS2 composes the relevant complete uploads in
both physical VRAM banks and retains the selected/unselected palette addends.

The earlier successful references, input goldens and both Windows run records
are preserved in
`TestOutput/gbc-integration/reference-before-generic-menus-5829`.
`generic-menus-reference-append.json` proves exact equality of every field in
the prior 445 and 5,384 entries. `make_gbc_texture_reference.py` reuses their
existing independent hashes and appends the reviewed new source fixture hashes,
without consuming application output or regenerating earlier Python rasters.

| New reference | Images | Backgrounds | Sprites | Pixels | Bytes | SHA256 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| THPS1 | 446 | 55 | 391 | 2,352,256 | 284,986 | `252136749023005efec160e3169cda0689ee95858a0c89650d039b6791fa3cc1` |
| THPS2 | 5,399 | 37 | 5,362 | 6,269,837 | 3,399,107 | `c61ff20082ef358b058f470817091f9923350d99f2e21c7fb1d6380dd3c7d986` |

Active references and portable Texture goldens are byte-identical. The new
frames contribute 256 and 13,824 pixels respectively. The new
`GbcGenericMenuTextureTests` theory has two cases covering all sixteen native
identities, source contexts, bounds/anchors, independent pixels and cancellation.
Earlier append tests are bounded to their original entry ranges. The complete
catalog tests retain all old/new metadata and pixel checks. The next coordinated
build and actual exports are pending at the time of this note.

The existing Windows oracle derives THPS1's appended group-0 sprite count from
the reference, so its immutable previously verified DLL supports the new five
sprite suffix without another oracle build. The production batch API has no
index selector; the authorized direct/folder/archive run therefore exports the
whole catalog for each title. Expected totals across six routes are
**17,535 PNGs / 25,866,279 pixels**. Each THPS1 route has 391 anchors; each
THPS2 route has 5,349 anchors and the unchanged 13 empty previews.

The root agent builds and executes these checks. Suggested fresh output and
record paths are below; the Windows application artifact directory may be
replaced with the root agent's chosen fresh directory. These commands have
not yet been executed for this append.

```powershell
python -B tools/research/gbc/run_gbc_texture_route_check.py --application TestOutput/gbc-generic-menus-windows-build/bin/NeversoftMultitool/debug_net10.0-windows10.0.19041.0_win-x64/NeversoftMultitool.dll --oracle TestOutput/gbc-generic-expansion-oracle-build/bin/GbcUiRouteOracle/debug/GbcUiRouteOracle.dll --rom "Sample/Builds/Tony Hawk's Pro Skater (GBC - Variants)/Variants/a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c/game.gbc" --reference TestOutput/gbc-integration/GbcThps1Textures.json --archive TestOutput/gbc-integration/thps1-level-archive-fixture.jar --output TestOutput/gbc-integration/windows-thps1-generic-menus-01 --record TestOutput/gbc-integration/windows-image-runs/thps1-generic-menus-01.json

python -B tools/research/gbc/run_gbc_texture_route_check.py --application TestOutput/gbc-generic-menus-windows-build/bin/NeversoftMultitool/debug_net10.0-windows10.0.19041.0_win-x64/NeversoftMultitool.dll --oracle TestOutput/gbc-generic-expansion-oracle-build/bin/GbcUiRouteOracle/debug/GbcUiRouteOracle.dll --rom "Sample/Builds/Tony Hawk's Pro Skater 2 (GBC - Variants)/Variants/9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3/game.gbc" --reference TestOutput/gbc-integration/GbcThps2Textures.json --archive TestOutput/gbc-integration/thps2-texture-archive-fixture.jar --output TestOutput/gbc-integration/windows-thps2-generic-menus-01 --record TestOutput/gbc-integration/windows-image-runs/thps2-generic-menus-01.json
```

The preserving wrapper records exact input hashes/commands and checks every
decoded RGBA pixel independently after export. It leaves earlier successful
binaries and outputs intact. The new route checks make no additional native
emulator claims. Source proofs remain qualified in `THPS1-GENERIC-REMAINING.md`
and the THPS2 remaining-kind1/menu proof notes.
