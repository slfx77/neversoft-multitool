# Neversoft Multitool

Neversoft Multitool (NMT) extracts, previews and converts the files of Neversoft's games and of the games built on their engines, from *Apocalypse* (1998) to *Tony Hawk's Proving Ground* (2007), across PS1, N64, Dreamcast, Game Boy, PS2, Xbox, GameCube, Windows, DS, PSP, Wii, Xbox 360, PS3 and mobile phones. It runs as a Windows app and as a command line for Windows and Linux.

No game files are included: it works with your own discs and dumps.

## Features

- **Archives and disc images**: WAD/HED, PKR, PRE, DDX, BON and PAK archives and ISO, BIN/CUE, IMG/CCD and GDI disc images, nested archives included.
- **Textures and audio**: textures and bitmaps to PNG; XA, VAB, VAG, PSS, ADX, KAT and SFX audio to WAV, with playback.
- **Video**: STR, SFD, PSS and VID1 movies with playback and conversion to MP4.
- **Models**: level geometry, characters, collision and animation to glTF (`.glb`) and Blender.
- **Scripts**: TRG level triggers to JSON and compiled QB scripts to `.q` source.
- **Mobile games**: sprites, scenes and animation of the J2ME, N-Gage and Zodiac games.

## Game support

<!-- game-compatibility:begin -->

**✓** works · **◐** partly works · **✗** not available · **CLI** command line only · **?** not rated yet · **n/a** the game has no such content.

| Game | Platform | Archives | Images | Audio | Video | Meshes | Actors | Animation | Levels | Collision | Scripts |
|---|---|---|---|---|---|---|---|---|---|---|---|
| [Apocalypse](docs/game-compatibility.md) | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
| [Disney's Extreme Skate Adventure](docs/game-compatibility.md) | GBA | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
|  | GameCube | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
|  | PS2 | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
|  | Xbox | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
| [Spider-Man](docs/game-compatibility.md) | Dreamcast | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
|  | N64 | ◐ | ◐ | ◐ | ? | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | Windows | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
|  | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
| [Spider-Man 2 - Enter Electro](docs/game-compatibility.md) | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
| [Tony Hawk's American Sk8land](docs/game-compatibility.md) | DS | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
| [Tony Hawk's American Wasteland](docs/game-compatibility.md) | GameCube | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | J2ME | ◐ | ◐ | ◐ | n/a | ? | CLI | CLI | CLI | ? | ? |
|  | Windows | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | Xbox 360 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
| [Tony Hawk's Downhill Jam](docs/game-compatibility.md) | DS | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | J2ME | ◐ | ◐ | ◐ | n/a | CLI | CLI | CLI | ◐ | ? | ? |
|  | Wii | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ? | ◐ | ◐ | ? |
| [Tony Hawk's Pro Skater](docs/game-compatibility.md) | Dreamcast | ? | ? | ? | ? | ? | ? | ? | ? | ? | ? |
|  | GBC | ◐ | ◐ | ◐ | ? | ? | CLI | ◐ | ◐ | ◐ | CLI |
|  | N-Gage | ◐ | ◐ | ◐ | n/a | CLI | CLI | CLI | CLI | CLI | ? |
|  | N64 | ◐ | ◐ | ◐ | ? | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
| [Tony Hawk's Pro Skater 2](docs/game-compatibility.md) | Dreamcast | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
|  | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | GBC | ◐ | ◐ | ◐ | ? | ? | CLI | ◐ | ◐ | ◐ | ? |
|  | N64 | ◐ | ◐ | ◐ | ? | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
| [Tony Hawk's Pro Skater 2X](docs/game-compatibility.md) | Xbox | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
| [Tony Hawk's Pro Skater 3](docs/game-compatibility.md) | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | GBC | ◐ | ◐ | ◐ | ? | ? | CLI | ◐ | ◐ | ◐ | ? |
|  | N64 | ◐ | ◐ | ◐ | ? | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
|  | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
| [Tony Hawk's Pro Skater 4](docs/game-compatibility.md) | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | J2ME | ◐ | ◐ | n/a | n/a | n/a | ◐ | ◐ | ✓ | ? | ? |
|  | Windows | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ✓ | ◐ |
|  | PS1 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
|  | Zodiac | ◐ | ◐ | ◐ | n/a | CLI | CLI | CLI | ◐ | CLI | ? |
| [Tony Hawk's Project 8](docs/game-compatibility.md) | J2ME | ◐ | ◐ | ◐ | n/a | n/a | CLI | CLI | CLI | ? | ? |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | PS3 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ? |
|  | PSP | ◐ | ◐ | ◐ | ◐ | ◐ | CLI | ◐ | ◐ | ◐ | ? |
|  | Xbox 360 | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ? | ? |
| [Tony Hawk's Proving Ground](docs/game-compatibility.md) | DS | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | J2ME | ◐ | ◐ | ◐ | n/a | n/a | CLI | CLI | CLI | ? | ? |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ? |
|  | PS3 | ? | ◐ | ◐ | ◐ | ◐ | ? | ? | ◐ | ? | ? |
|  | Wii | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ? | ◐ | ◐ | ? |
|  | Xbox 360 | ? | ◐ | ◐ | ◐ | ? | ? | ? | ? | ? | ? |
| [Tony Hawk's Underground](docs/game-compatibility.md) | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | J2ME | ◐ | ◐ | ◐ | n/a | ? | CLI | CLI | CLI | ? | ? |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
| [Tony Hawk's Underground 2](docs/game-compatibility.md) | GBA | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
|  | J2ME | ◐ | ? | ? | ? | ? | ? | ? | ? | ? | ? |
|  | Windows | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
|  | PS2 | ◐ | ◐ | ◐ | ◐ | ◐ | ? | ◐ | ◐ | ◐ | ◐ |
|  | Xbox | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ |
| [Tony Hawk's Underground 2 Remix](docs/game-compatibility.md) | PSP | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ◐ | ? |
| [Tony Hawk's Underground Level Pack](docs/game-compatibility.md) | J2ME | ◐ | ◐ | ◐ | n/a | ? | CLI | CLI | CLI | ? | ? |

A row covers every build of the game on that platform (demos, prototypes, regional releases and handset packages) and shows the best rating among them. [Game compatibility](docs/game-compatibility.md) rates each build, explains every rating and lists the current work.

<!-- game-compatibility:end -->

## Download

Get the latest build from [Releases](https://github.com/slfx77/neversoft-multitool/releases). One ZIP holds every program:

| Folder | Program |
| --- | --- |
| `NeversoftMultitool-GUI/win-x64` | The Windows app (Windows 10 version 1809 or later, x64) |
| `NeversoftMultitool-CLI/win-x64` | The command line for Windows |
| `NeversoftMultitool-CLI/linux-x64` | The command line for Linux (extract with `unzip` to keep the executable bit) |

Each program carries its own .NET runtime. SFD and VID1 video conversion needs [FFmpeg](https://ffmpeg.org/) on `PATH`.

## Usage

Start `NeversoftMultitool.exe` and open a game folder, an archive or a disc image in **Explore**. The sidebar also holds archive extraction, the game unpacker and the QBKey hash reviewer. The command line works on the same sources:

```bash
NeversoftMultitool unpack "path/to/game" -v                          # every archive in a game folder, nested ones too
NeversoftMultitool archive "Tony Hawk's Pro Skater (USA).cue" -o out  # one archive or disc image
NeversoftMultitool mesh skater_muska.skin.ps2 -o out                 # a model to glTF, textures and skeleton found
NeversoftMultitool audio "path/to/sounds" -o out                     # audio to WAV
NeversoftMultitool qb level.qb -o out                                # a compiled script to .q source
```

Every command and subcommand is listed in the [command-line reference](docs/cli-reference.md).

## Documentation

- [Game compatibility](docs/game-compatibility.md): every build's ratings, the current work and the evidence
- [Development status](docs/development-status.md): work on `main` since the last stable release
- [Formats in v1.3.4](docs/formats-supported.md) and the per-format notes in [docs/formats](docs/formats)
- [Mobile games](docs/formats/mobile-support.md): the mobile commands, with their [verified coverage and limits](docs/formats/mobile-parity.md)
- [Platform coverage](docs/corpus-robustness.md): the per-platform audit of the corpus
- [Command-line reference](docs/cli-reference.md)
- [Building from source](docs/building-from-source.md), with the project layout
- [Credits](docs/credits.md): the projects NMT learned from, and the tools it replaced

## License

Zero-Clause BSD (0BSD); see [LICENSE.md](LICENSE.md). Adapted third-party code keeps its own license; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
