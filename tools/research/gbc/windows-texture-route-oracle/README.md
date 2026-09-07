# Windows GBC Texture route oracle

This harness calls the compiled Windows application's actual texture classifier,
count, child listing, RGBA preview, direct-file/folder scanners and PNG batch exporter.
Its optional synthetic JAR checks one verified cartridge plus two rejected
candidates (unknown identity and wrong size). Every route independently checks
every default image and exports its complete PNG batch. Folder scanning uses a
retained private copy of the original cartridge. It verifies original cartridge,
private copy, archive and independent-reference hashes after export.
This is reflection-based route validation;
it does not launch or visually automate the GUI.

Build with the team's shared build lock:

```powershell
dotnet build tools/research/gbc/windows-texture-route-oracle/GbcUiRouteOracle.csproj --artifacts-path TestOutput/gbc-build -m:1 -p:UseSharedCompilation=false -p:RunAnalyzers=false
```

Run the resulting `GbcUiRouteOracle.dll` with positional arguments:
Windows application DLL, cartridge, fresh export directory, independent JSON
reference, and optional synthetic JAR. Generate the current combined references
with `python -B tools/research/gbc/make_gbc_texture_reference.py`. Use
`TestOutput/gbc-integration/GbcThps1Textures.json` (or titles 2/3), whose `entries`
contain the original bitmap prefix followed by isolated default sprite frames
and then any bounded font atlases.
Each entry retains the source context, local/source frame identifiers, appearance,
tilemap origin, OAM offsets, object anchor, canvas origin, nullable font sheet
and palette style, and RGBA hash. Font atlases have no object anchor.
The reference is composed only from the source/Python/native-backed title goldens;
application output never supplies expected values.

The harness verifies all facade fields and their child-row projections, every
preview pixel, cache identity, invalid-index handling and preview cancellation.
It preserves the authored anchors without recentering. The report lists each
route separately, including its independently predicted output directory and
complete PNG membership. Outputs use a `game.gbc-images/<verified-title-id>` directory with separate
`bitmaps`, `sprites` and `fonts` subdirectories. Current references expect
438 THPS1, 5,312 THPS2 and 3,412 THPS3 images: 101 backgrounds, 9,053 sprite
frames and eight font atlases in total. Dynamic text remains outside this list.

Older bitmap-only references are explicitly rejected for the broadened Texture
route. They remain unchanged in the dedicated bitmap Core/CLI tests and retained
historical route reports; the new references also assert their complete bitmap
prefix. Sprite timeline scheduling and full-scene composition remain outside
this image route.

Then run `python -B tools/research/gbc/validate_bitmap_texture_export.py <export>`
to independently decode every PNG from every route and compare exact paths,
dimensions and RGBA pixels directly with the original independent reference.
The verifier also checks its input-golden hash chain, source hashes and metadata
counts. Legacy schema-1 report verification remains available for retained older
bitmap-only runs.

Before changing the live reference inputs, `snapshot_gbc_texture_references.py`
can preserve the exact reference/golden chain from completed runs. Use the PNG
verifier's `--snapshot <directory>` option for those historical exports. The
9,151-image baseline is retained at
`TestOutput/gbc-integration/reference-baseline-9151`.
