# Building from source

## Requirements

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download)
- Windows 10 version 1809+ (for GUI mode)
- CLI mode works on Windows, Linux, and macOS
- [ffmpeg](https://ffmpeg.org/) on `PATH` for SFD/VID1 video conversion

## Build

Clone with submodules (`git clone --recursive https://github.com/slfx77/neversoft-multitool.git`); Multitool.Shared is a public submodule.

```bash
# Build (GUI + CLI)
dotnet build src/NeversoftMultitool/NeversoftMultitool.csproj

# Build and run tests
dotnet build tests/NeversoftMultitool.Tests/NeversoftMultitool.Tests.csproj
tests/NeversoftMultitool.Tests/bin/Debug/net10.0/NeversoftMultitool.Tests.exe
```

## Architecture

The project uses multi-targeting to produce both a cross-platform CLI and a Windows GUI from a single codebase:

- **`net10.0`** — Cross-platform CLI using System.CommandLine + Spectre.Console
- **`net10.0-windows10.0.19041.0`** — WinUI 3 GUI with Mica backdrop

Shared format logic lives in `Core/` and is used by both targets. GUI code in `App/` is excluded from cross-platform builds via conditional compilation (`#if WINDOWS_GUI`).

```
src/NeversoftMultitool/
  Core/                    # Shared format logic
    BinaryIO/              # BinaryReader extensions, ImageWriter
    Formats/
      Texture/             # PSX, PVR, PS2 TEX, RW TXD, Xbox TEX, NGC decoding
      Rle/                 # RLE/BMR bitmap conversion
      Archives/            # WAD, PKR, PRE, DDX, BON, PAK extraction
      ArchiveFs/           # Read-only filesystem over any archive (nested opens)
      DiscImage/           # ISO9660/XDVDFS/GCM disc images (iso, cue, ccd, gdi)
      Audio/               # XA, VAB, VAG, ADX, KAT, SFX, PSS decoding
      Mesh/                # PSX/DDM/RW/PS2/Xbox meshes → glTF
      Collision/           # COL collision meshes → glTF
      Animation/           # SKA + PSX skeletal animation
      Trg/                 # TRG level trigger/script parsing
      Qb/                  # QB compiled-script decompilation
      Video/               # SFD, STR video conversion
      Vid1/                # THAW GameCube VID1 decoder
      GsDump/              # Software GS replay (PCSX2 .gs validation)
  CLI/                     # Command-line interface
  App/                     # WinUI 3 GUI (Windows only)
    Tabs/                  # One tab per format family
```

## Code Guardrails

- C# files should stay under a soft 500-line limit. Existing exceptions are tracked in repo-policy tests and should be reduced over time instead of adding new ones.
- `partial class` usage should stay limited to UI XAML code-behind and cases where source generation requires it, such as `[GeneratedRegex]`.
