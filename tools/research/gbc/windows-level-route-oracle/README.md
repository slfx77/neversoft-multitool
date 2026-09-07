# Compiled Windows Levels route oracle

This console harness invokes the actual Windows application's level scanner,
source-bound rows, layer renderer and PNG exporter without opening a visible
window. It checks direct cartridge, folder and synthetic JAR discovery, requires
zero mesh counts, and compares every preview against independent ROM-derived
RGBA hashes. It exports every available layer through all three routes.

Build separately after the Windows application build has finished:

```powershell
dotnet build tools/research/gbc/windows-level-route-oracle/WindowsLevelRouteOracle.csproj --artifacts-path TestOutput/gbc-build -m:1 -p:UseSharedCompilation=false
```

Pass five arguments to the resulting console DLL:

1. The compiled Windows `NeversoftMultitool.dll`.
2. A verified `game.gbc`, in a folder containing only that cartridge as level content.
3. An output directory under `TestOutput`.
4. Independent JSON with `levels`, each containing `name`, `pixelWidth`,
   `pixelHeight` and `backgroundRgbaSha256`; THPS3 also requires `diagnosticRgbaSha256`.
5. A synthetic JAR from `build_texture_archive_fixture.py`, containing the same
   cartridge, an altered same-size cartridge and a truncated cartridge.

THPS3's existing `GoldenFiles/GbcThps3Levels.json` has the required reference
shape. The THPS1/2 independent level-export verifiers produce compact equivalents
under `TestOutput/gbc-integration/thps{1,2}-level-ui-golden.json`.

After the harness passes, independently decode every written PNG:

```powershell
python -B tools/research/gbc/validate_windows_level_export.py OUTPUT INDEPENDENT_JSON
```

The two reports are `ui-level-route-verification.json` and
`png-level-verification.json`. The latter checks actual file membership, PNG
pixels, reference hashes, and preservation of both the original cartridge and
the archive fixture. Neither report is a visual UI automation test or proof of
live object, animation or collision simulation support.
