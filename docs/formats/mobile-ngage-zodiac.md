# N-Gage THPS and Zodiac THPS4 asset containers

Evidence from the imported corpus on 2026-09-05. Both platforms are in scope;
Disney remains deferred, and VERT and unofficial MeBoy packages are excluded.
These observations describe the supplied variants, not every DTRZ or Palm game.
Game applications were inspected as bytes and were never executed.

The new `DtrzArchive` and `ZodiacArchive` readers expose the two outer game-data
containers. Extracting them preserves the original member names and payloads.
That establishes container support; it does not establish rendering or playback
of every payload format.

## Reproduce the measurements

From the repository root:

```powershell
python tools/research/mobile-native/inspect_native.py
python tools/research/mobile-native/inspect_native.py --entries
```

The standard-library script reads `Sample/Builds/mobile-catalog.json`, locates
the imported variants, checks every member range, decompresses all DTRZ members
in memory, and prints JSON. `--entries` includes member hashes, offsets, header
bytes, and sizes. It does not write game files. The script also verifies the
Zodiac PRC resource directory and decompresses its ARMZ resource as data.

## Corpus identity

Paths below are relative to the imported variant's `Contents` directory.

| Title | Package SHA-256 | Member path | Member bytes | Member SHA-256 |
| --- | --- | --- | ---: | --- |
| THPS / N-Gage | `427a75ca5c45de74edb9275b97fecfc69f4e1d7f65af19dd9723850f454149ed` | `system/apps/tonyhawk/game_data.dz` | 10,359,607 | `25d08de1eae83489e96d9dde76291bb3f0bfc82df0627ba9cec4e34a48738eaa` |
| THPS4 / Zodiac | `d5251ad5971e2a030c99a8b3c5f94e7fe30d8b143cf2d08f495d7a1c27fbca60` | `Tony Hawk 4/TonyHawk-THSL/THSL.dat` | 14,993,998 | `42a64b237715bb4769e54059b396749b137284b43caec1b635074540af2fc721` |
| THPS4 / Zodiac | same package | `Tony Hawk 4/Tony Hawk 4.prc` | 745,131 | `9688fd555fc5c497ff88752be28e69fb322c79841a38c037acb5059161b5404f` |

The N-Gage root `game.id` contains `TonyHawk 2.8`. Its
`system/apps/tonyhawk/tonyhawk.exe` is 475,512 bytes, SHA-256
`be0fa0bbd568332bd06dcf471cf59ad1bbccb941d347f857a2d18b1dd14f3b25`,
with the Symbian `EPOC` signature at offset `0x10`.

## N-Gage DTRZ layout

All integer fields below are little endian. The general family is also
documented by the authors of [Game Extractor](https://www.watto.org/specs.html?specs=Archive_DZ_DTRZ)
and [dade's Derbh reader](https://dade.readthedocs.io/en/latest/api/marmalade.html).
Their broader variants should not be substituted for the measured layout here.
In particular, this sample has no gzip trailers at all.

| Offset | Layout | Observed value |
| --- | --- | --- |
| `0x00` | 4-byte magic | `DTRZ` |
| `0x04` | `u16` file count | 428 |
| `0x06` | `u16` directory count, including root | 199 |
| `0x08` | empty root string | `00` |
| `0x09` | 428 NUL-terminated ASCII filenames | First `2playerTopBar-FR.bmp`, last `ware.vab` |
| after filenames | 198 NUL-terminated directory strings | 97 `boards`, 97 `boardt`, 4 `splashes` |
| `0x1C22` | 428 records of `{u16 folderIndex, u16 fileIndex, u16 flags}` | File index equals row index; flags `0xFFFF` |
| `0x262A` | `{u16 tableVariant, u16 count}` | `{1, 428}` |
| `0x262E` | 428 records of `{u32 offset, u32 sizeA, u32 sizeB, u32 method}` | Both sizes equal decoded length; method 8 |
| `0x40EE` | first encoded member | See framing below |

Folder indices used by the attribute table are 0, 1, 98, and 195. Repeated
directory strings are actual table entries; deduplicating this table before
resolving indices would corrupt names.

Offsets are absolute and strictly increasing in the supplied variant. Each
encoded member ends at the next member's offset; the final member ends at EOF.
Every member begins with exactly `1f 8b 08 00 00 00 00 00 00 0b`, followed by a
raw DEFLATE stream. The stream reaches its end exactly at that member's boundary,
with no unused bytes. There is no 8-byte gzip checksum/size footer. A generic
gzip decoder therefore rejects most members when it interprets the following
member's header as a footer. The archive reader exposes `Offset = member + 10`
and `CompressedSize = encodedSize - 10` for the existing raw DEFLATE pipeline.

All **428/428** streams decompress to their declared sizes: **16,765,652 bytes**
in total. The SHA-256 of decoded payloads concatenated in directory order is
`0fe3399a2e0da7cfa82684a90f3ca3e9471fbb54212e610f5b0b7a3cd96689eb`.
This is a stronger extraction check than merely counting outputs.

| Payload family | Count | Evidence and integration opportunity |
| --- | ---: | --- |
| BMP | 289 | Standard `BM` headers; first image is 176x23, 8-bit indexed, 5,126 bytes |
| PSX | 88 | All begin `04 00 02 00`, accepted by existing PSX mesh and texture header readers |
| TRG | 13 | All `_TRG`; nine version 2.1 and four version 2.0 |
| VAB | 10 | All `pBAV`, version 7; candidate for `VabExtractor` |
| REC | 10 | Replay blobs; preserve pending a dedicated reader |
| FNT | 9 | Binary font resources; no new compatibility claim |
| TXT | 4 | Credits, localization, music credits, and a compression-related table |
| GIF | 4 | Standard `GIF87a`/`GIF89a` splash screens, 176x208 |
| DAT | 1 | `instructions.dat`, binary resource |

`bits.psx`, at encoded offset `0xA3A0`, expands to 26,942 bytes with SHA-256
`94a6b213471bd642fb2cb70e6d5119e7f808e533e9a89dbaf30ee5c9b5228fbd`.
It has zero objects at header `+8`, so a null mesh result is expected even when
texture parsing works. Actual geometry, texture palettes, animation, and scene
scale need separate decoder checks. `TrgFile.IsSpiderMan` currently names the
minor-version-1 grammar after Spider-Man; nine N-Gage files also carry that
minor version. Do not infer title identity from that property.

Seven adjacent soundtrack files (`dk.dat`, `primus.dat`, `speed.dat`, `st.dat`,
`unsane.dat`, `vandals.dat`, `vilified.dat`) begin `OggS`. Their first packets
contain `01 vorbis` and identify **one channel at 8,000 Hz**. The generic `.dat`
suffix must not be used to classify them as Zodiac containers. This is a
content-based audio route now implemented in the Audio tab and CLI; all seven
tracks match independent reference PCM. `nokia.dat` is unrelated data. See
[mobile audio](mobile-audio.md) and the [N-Gage asset audit](mobile-ngage-assets.md).

## Zodiac THSL.dat layout

The entire directory and all 33 payloads are contiguous, without alignment or
inter-entry padding. Every directory path begins with the virtual installation
prefix `\PALM\PROGRAMS\TonyHawk-THSL\`. Removing precisely this prefix exposes
relative member names; accepting arbitrary absolute paths would be incorrect.

| Offset | Layout | Meaning |
| --- | --- | --- |
| `0x00` | `u32 LE` | Entry count 33 |
| `0x04 + i*76` | 64 bytes | NUL-terminated ASCII installation path, zero padded |
| row `+64` | `u32 LE` | Path-associated word; preserve as unknown metadata |
| row `+68` | `u32 LE` | Absolute payload offset |
| row `+72` | `u32 LE` | Payload byte length |
| `0x9D0` | payloads | Exactly `4 + 33*76` |

All payload ranges end exactly where the next begins, and the final range ends
at `0xE4CA4E`, the file length. There are 14,991,486 member bytes. The first member
`LicenseFont.fnt` occupies `[0x9D0, 0x23EF)`; the last `gregland.lvc` occupies
`[0xE48353, 0xE4CA4E)`.

For all 33 current paths, the word at row `+64` equals the XOR of little-endian
4-byte words of the uppercased full path (zero padded), XOR `0x00666600`.
The constant may encode a path prefix or a hash seed. A single installation
does not establish a general hash algorithm, and this is **not a payload CRC**.
The production reader does not use it for validation or populate `ArchiveEntry.Crc`.

Detection requires the complete directory structure, known installation prefix,
safe relative names, unique paths, bounded counts, and contiguous payloads to
EOF. It does not require the sibling PRC or depend only on the `.dat` basename.

| Payload family | Count | Findings |
| --- | ---: | --- |
| FNT | 6 | Five structured fonts and `icons.fnt` (9,216 bytes, starts with repeated `1f f8` words) |
| VAG | 10 | Actually KVAG: 14-byte header and SSI IMA ADPCM data |
| BIN | 1 | `sprites.bin`, begins with a table of small little-endian values |
| LVC | 16 | Models, textures, sound effects, pedestrian data, and 12 scene/level resources |

All ten `thps401.vag` through `thps410.vag` begin `KVAG`. Header `+4` is encoded
size (always member size minus 14); `+8` is sample rate 11,025; `+12` is a zero
16-bit stereo flag. This matches the official
[FFmpeg KVAG demuxer](https://www.ffmpeg.org/doxygen/8.0/kvag_8c_source.html),
which uses `ADPCM_IMA_SSI`. A read-only smoke check fed all ten bounded member
byte ranges through installed FFmpeg (`-f kvag -i pipe:0 -f null -`); all ten
completed successfully. They must not be sent through the existing Sony
`VAGp`/SPU decoder merely because their extensions are `.vag`.

Every LVC starts with `70` followed by three bytes consistent with a decoded
length, then `7f` and plausible literal bytes. `modldata.lvc` begins at archive
offset `0x307F62`; `S3D 06` appears at member `0x1D`. `textures.lvc` starts at
`0x494C5F`; `hawk_body_pal_start` appears at member `0x09`. Existing
`GbaThps4RiderModel` supports an `S3D` version-6 model family, which gives a
specific reuse target once compression and relative offsets are established.
Plain GBA BIOS RLE, with either the standard run bias or nearby variants, does
not consume these streams to the declared sizes. Subsequent static ARM
tracing recovered the actual codec: all 16 LVCs now decode with exact source
closure. Six model payloads are byte-identical to GBA THPS4 and use its shared
model/animation writers. See [Zodiac LVC and model support](mobile-zodiac-lvc.md).

## Zodiac PRC application resources

The PRC has name `TonyHawk` at `0x00`, type `appl` at `0x3C`, creator `THSL` at
`0x40`, and big-endian resource count 15 at `0x4C`. Its table starts at `0x4E`
with 10-byte records `{char[4] type, u16 BE id, u32 BE absoluteOffset}`. Entries
are in increasing offset order and run through EOF. The two bytes between the
table end (`0xE4`) and first resource (`0xE6`) are zero.

Resources comprise three `Talt`, one `taic`, two `tAIB`, one `tAIN`, one `tver`,
two `tFRM`, one `MBAR`, one `ARMZ`, two `code`, and one `data`. `tver` resource
1000 at `0x119A` contains `1.0.2`. `ARMZ` resource 1 spans
`[0x138A, 0xB5756)` and is a standard gzip stream with filename `ARMC0001`.
It expands to 2,032,060 bytes with SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
Unlike DTRZ members, this gzip stream passes normal trailer validation.

The decoded ARM data has game font paths at `0x186EAC` and `0x18DAC0`, a
Semi Logic developer credit at `0x188568`, and Vicarious Visions credits at
`0x18BDDA`. It is useful material for static analysis of LVC loading and the
path-associated directory word. The outer data archive can be read without
decoding or executing this application.
