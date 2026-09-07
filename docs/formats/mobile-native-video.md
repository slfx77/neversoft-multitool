# Native mobile prerecorded-video applicability

This audit covers only the imported N-Gage THPS and Zodiac THPS4 packages.
It inventories every supplied file, every DTRZ/THSL member and every Palm PRC
resource, and examines decoded native code statically. No game or launcher was
executed. Reproduce the machine-readable report with:

```text
python tools/research/mobile-native/inspect_native_video.py --json output/mobile-native-video-audit.json
```

The supplied carriers contain no identified prerecorded-video asset. N-Gage's
four splash GIFs are single-frame images; its ten `.REC` files are game replays.
Zodiac's retained **View Movies** menu selects embedded controller-input replays.
These are authored replay assets, not an encoded picture sequence. Video
applicability can therefore be recorded as absent for these supplied carriers,
while replay preservation remains a separate asset task. This is a bounded
corpus conclusion, not a claim about every release or an absence proof based on
filename extensions alone.

## N-Gage: complete carrier inventory

Package SHA-256:
`427a75ca5c45de74edb9275b97fecfc69f4e1d7f65af19dd9723850f454149ed`.

The package supplies 36 files. `game_data.dz` contains 428 fully decoded members,
totaling 16,765,652 bytes: 289 BMP, 88 PSX, 13 TRG, 10 VAB, 10 REC, 9 FNT,
4 TXT, 4 GIF and 1 `instructions.dat`. Its decoded-member aggregate is
`0fe3399a2e0da7cfa82684a90f3ca3e9471fbb54212e610f5b0b7a3cd96689eb`.
All seven external music `.dat` files carry Ogg Vorbis identification packets
with one channel at 8,000 Hz. They are audio streams, as corroborated by the
existing audio extraction smoke.

All four GIFs were parsed with Pillow, including frame traversal. Each is
176x208 and has exactly one image frame:

- `splashes/Activision_Splash.gif`
- `splashes/i3d_Splash.gif`
- `splashes/neversoft_splash.gif`
- `splashes/Nokia_Splash.gif`

The native startup routine at virtual address `0x449398` passes those four
filenames to `0x448F64`, with a `0x7D0` duration argument. That routine prepares
a 176x208 rectangle and an image buffer, calls the GIF loader at `0x448E6C`,
then repeatedly presents that buffer. There is no frame stream in these assets.
The executable also retains six `e3\...gif` paths which are not supplied in
the archive; they are not counted as available assets.

### Audit the actual program, not only its launcher

Four supplied E32 applications contain gzip-wrapped `LXCE` images. Their final
little-endian word points to the gzip member; the gzip data ends before that
footer. Ordinary gzip decompression, including checksum/EOF validation, yields:

| File | Gzip offset | Decoded bytes | Decoded SHA-256 |
| --- | ---: | ---: | --- |
| `tonyhawk.exe` | `0x3A4` | 928,312 | `aaff134ecd7321edd2fd080bb66877f525409f99b6ab5088f761114472c4746e` |
| `tonyhawk.app` | `0x3DC` | 10,808 | `c91e36668c97f0c02f79a93ce5fa2c8d1235926997037bf976a6077f6927e3a0` |
| `gsbapp.app` | `0x3DC` | 160,824 | `06699662f209d6f43c533a648c993bc18b7d32d169785d33323f958bb8e467c8` |
| `airplayserver.exe` | `0x3A4` | 52,792 | `a27e266aad27b702f45dfb23ec4883473a98b3f96deea7834ca18a94f9978c32` |

The verified LXCE header is 56 bytes. Four stored segment lengths at
`+0x14,+0x24,+0x2C,+0x34` account exactly for the remainder of each decoded
image. Segment virtual addresses are at `+0x10,+0x20,+0x28,+0x30` and the image
base at `+8`. The import segment contains complete, zero-terminated, 20-byte
PE-style descriptors with bounded ordinal lookup arrays. The audit resolves
the names and ordinals rather than relying only on DLL-like printable strings.

`tonyhawk.exe` has 16 imported libraries: APGRFX, APPARC, BLUETOOTH,
BTEXTNOTIFIERS, BTMANCLIENT, EFSRV, ESOCK, ESTLIB, EUSER, FBSCLI, GAMECOMMS,
**MEDIACLIENTAUDIOSTREAM**, NOKIAFC, SDPAGENT, SDPDATABASE and WS32. Its code
segment starts at decoded offset `0x38`, virtual address `0x401000`. Every
N-Gage address in this document is a virtual address in that decoded image.
The audio-stream dependency and `vorbis` identifier agree with the music
carriers; no video-specific dependency or loader path was identified.

The complete inventory includes 19 native executable/library files. Eighteen
have bounded readable import tables, including the four LXCE payloads. The
remaining `system/apps/tony/tony.app` is a **truncated 416-byte E32 file**: its
header declares code ending and imports beginning at `0x1380`, outside EOF.
The report explicitly records that limitation instead of treating its missing
import table as an empty one. All bytes actually supplied were still audited.

### REC assets are replay state

Each `DEMOA.REC` through `DEMOJ.REC` is exactly `0x6000` bytes. The main program
copies the initial `demoA.rec` name at `0x4447DC–0x4447E4` into the filename
buffer at `0x650980`. The attract-playback path at `0x45EBF0–0x45EC1C` loads
that buffer, increments character four, and wraps after `J` to `A`.

The loader at `0x499C7C` reads the named resource and copies `0x6000` bytes into
the first replay buffer; a second non-null replay destination receives a
second `0x6000` block. The metadata loader at `0x499BCC` reads five signed
halfword settings from source `+0x22C..+0x234`, a word from `+0x200`, and five
pairs of words from `+0x204`. Those settings are applied back to game state at
`0x445748–0x445788`. This ties the ten carriers to the game's replay path,
rather than to a video decoder. The report retains each carrier hash and the
referenced metadata; it does not pretend to decode every replay state field.

## Zodiac: View Movies selects controller recordings

Package SHA-256:
`d5251ad5971e2a030c99a8b3c5f94e7fe30d8b143cf2d08f495d7a1c27fbca60`.
The package contains three files: installation text, `Tony Hawk 4.prc`, and
`THSL.dat`. The latter has 33 contiguous members through EOF: six fonts, ten
KVAG audio carriers, one sprite bank and sixteen LVC streams. All sixteen LVC
streams decode to exact EOF. Twelve are scene banks, with the remaining four
being models, textures, effects and pedestrian data. The PRC directory contains
15 bounded resources: icons/forms/menu/version/name data, two 68k code resources,
one data resource and the gzip ARMZ image. See
[mobile-ngage-zodiac.md](mobile-ngage-zodiac.md) and
[mobile-zodiac-lvc.md](mobile-zodiac-lvc.md) for their individual identities.

All Zodiac addresses below are offsets in the 2,032,060-byte decoded ARMZ image,
SHA-256 `d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.

The retained strings include `View Movies`, `Pro Movie!`, `View Replay` and
`Watch Replay`. Their presence warranted tracing the actual consumer:

1. `View Movies` at `0x187E5C` is referenced by the menu constructor at
   `0x2A358`, which supplies state id 14.
2. The state dispatcher at `0xC540` routes id 14 through `0xC8E0` to the
   constructor at `0x3095C`. That screen lists skater names from `0xF8364`
   and checks the selected skater's unlock flag.
3. Activation at `0x30668` calls `0x5B820` with the selected skater index.
   That routine rebases exactly 21 pointers in the table at `0x9481C` and
   assigns the selected pointer to global `0x18EAF4`.
4. `0x5BA98` restores the selected record's game settings, nine stats, six
   slot mappings and seven eight-byte trick records. This initializes game
   state, not an image decoder.
5. `0x5C49C–0x5C4AC` passes the selected record at `+0x4C` to veneer
   `0x29A38`, reaching Thumb input-reader constructor `0x84330`.
6. Its tick method at `0x846D0` reads little-endian words containing a control
   mask and a repeat count. Legacy words use the high byte for controls and
   low byte for repeat state; the alternate format is selected by prefix
   `0xFFFE`. The reconstructed input mask is applied at `0x8486A`.

Every supplied record uses the legacy prefix value 4 at `+0x4C`; its first
event is read after the constructor's initial two-byte advance, at `+0x4E`.
All 21 streams reach a `0xFF00` terminator before the next listed record (or
the explicit final-record audit bound). The independent report records all
offsets, settings prefixes, event words and source hashes. Their source spans
through the terminator total **10,882 bytes**, with **4,601 event words**;
the aggregate in pointer-table order is
`c72f62acfd54b293199ba4e8df9ac8f4c55c1abc22cfdf94ae816ddff0b665e3`.
Padding and neighboring bytes are excluded. Tick rate and full input semantics
are not inferred, and the audit does not generate gameplay frames.

The startup branding resources `activio.lvc` and `tnylogo.lvc` are among the
twelve scene banks already decoded and rendered by `zodiac-scene`. They are
tile/metatile images, and have the same validated scene container structure as
the gameplay surfaces.

## Signature scan limits

The audit also searches every decoded member and complete native program for
common AVI/ISO-media/MPEG/Theora/Matroska/QuickTime markers. It reports offsets
as **candidates**, not automatic format classifications. Several isolated MPEG
start-code byte sequences occur inside known BMP, PSX, TRG and Zodiac Shipyard
tile data; none forms a bounded video carrier. No such candidate occurs in the
decoded Zodiac ARM image or the main N-Gage LXCE program.

An absence of signatures alone would be insufficient. Here it complements the
complete member inventory, decoded launcher/import audit, single-frame GIF
parsing and native replay consumers. Replay extraction and any later scene
binding work concern authored assets; reproducing the game's simulation is
outside this prerecorded-video determination.
