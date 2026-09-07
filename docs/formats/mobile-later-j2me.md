# Later Tony Hawk J2ME resource formats

Examined 2026-09-05 against [mobile-catalog.json](../../Sample/Builds/mobile-catalog.json):
13 imported Downhill Jam, 88 Project 8, and 76 Proving Ground packages. Quarantined
packages, VERT, unofficial MeBoy wrappers, and Disney are excluded from this pass.
Counts below include repeated resources across distinct package variants; they
are not counts of distinct artwork or original commercial releases.

The first useful implementation is the shared Project 8 / Proving Ground
`res*.raw` archive reader. It exposes existing PNG and MIDI files without needing
the sprite, level, or animation formats. Downhill Jam already stores its resources
as named loose JAR entries and requires a separate geometry implementation.

## Reproducing the census

```powershell
python tools/research/mobile-later-j2me/resource_census.py
```

The [read-only inspector](../../tools/research/mobile-later-j2me/resource_census.py)
reads the catalog and imported `original.jar` files, verifies each package SHA-256
and every ZIP entry CRC, validates every resource bundle and routing table, and
prints JSON with package paths/hashes, format counts, resource types, bundle
hashes, and language table counts. It never extracts or executes the games.
Standard-format counts use signatures/header checks; they do not claim a full
image/audio decode or rendering validation.

Java loader evidence was obtained with the installed JDK's `javap -c -p` against
the imported `Contents` directories. This disassembles classes without executing
their initialization or game code. Obfuscated class/method names below identify
the specific representative package, not an ABI shared by every variant.

## Families and counts

| Title | Packages | Organization | Resource bundles | Bundled entries |
| --- | ---: | --- | ---: | ---: |
| Downhill Jam | 13 | Named loose resources; Mascot Capsule v3 API references | 0 | 0 |
| Project 8 | 88 | 47 monolithic; 41 split with `table.raw` | 249 | 8,815 |
| Proving Ground | 76 | 16 monolithic; 60 split with `table.raw` | 362 | 12,211 |

Project 8 and Proving Ground use the same resource container and string-table
layouts. The family is labelled InfoSpace in the inspector; the Proving Ground
variants `bde808d5…` and `da886998…` retain explicit
`com/infospace/mobile/games/THPN` and framework class paths. Forty-one Proving
Ground packages contain `WRAPPER.class` and HOVR resources. These wrapper
differences do not change the validated resource format and are not treated as
separate game engines.

| Files inside resource bundles | Project 8 | Proving Ground |
| --- | ---: | ---: |
| PNG | 3,225 | 4,344 |
| Standard MIDI | 395 | 437 |
| SMAF / `MMMD` | 0 | 5 |
| Empty resources | 154 | 351 |
| Other binary resources | 5,041 | 7,074 |

All 611 bundles validated exact outer length, complete directory, unique resource
IDs, known resource types, ordered contiguous ranges, and exact final EOF. Across
the 164 packages these expose 21,026 entries. IDs are also unique across the
bundles within each package. Empty entries are real table records and must be
preserved.

Loose standard files, outside these bundles:

| Title | PNG | BMP | MIDI | AMR | MP3 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Downhill Jam | 1,287 | 65 | 36 | 204 | 1 |
| Project 8 | 91 | 0 | 19 | 0 | 0 |
| Proving Ground | 159 | 0 | 15 | 0 | 0 |

The MP3 is `data/sound/1.mp3` in Downhill Jam `363edabd…`; its header begins
`FF F3 48 AA`. A separate `ffprobe` check identified MP3, 16,000 Hz, two channels.
The census reports it under `.mp3` extension counts and leaves it in the generic
magic category because it does not implement MPEG frame parsing.

A subsequent packet audit identifies a source anomaly in that 241,667-byte MP3
(SHA-256 `f11a14fbca75bf27c1b15de4979d87870920c4209805efaf9448deb21de1b347`).
FFmpeg skips 93 leading bytes, then reads 1,650 complete 144-byte frames with
header `FF F3 48 64` at offsets 93 through 237,549. The last complete frame ends
at offset 237,693. All remaining 3,974 bytes are zero, with no ID3/APEv2 trailer.
`ffprobe -show_packets` reports these zeros as one final 3,974-byte packet;
FFmpeg's decoder reports its sole invalid-packet error there. This is not a
truncated last frame. Strict `-xerror` decoding of the original fails after
producing 3,801,600 signed-16-bit PCM bytes. A read-only stdin experiment using
only the identified frame span `[93,237693)` succeeds without warnings and
produces exactly the same PCM bytes, SHA-256
`ecd098aa027d775362b18d34778798bd3a47ad0dddf5d15df56ea34813c3a362`.
That is 950,400 stereo sample frames, or 59.4 seconds at 16 kHz. No repaired source
or audio was written during this audit; container extraction preserves the original.

## `res.raw`, `res2.raw`, …

All multibyte numbers are big-endian. There is no identifying magic string.

| Absolute offset | Size | Meaning |
| --- | ---: | --- |
| `0` | 4 | Bytes following this field: exactly `fileLength - 4` |
| `4` | 1 | Unsigned entry count `N` |
| `5 + 10*i` | 1 | Unsigned resource ID |
| `6 + 10*i` | 1 | Resource type |
| `7 + 10*i` | 4 | Offset relative to the payload region |
| `11 + 10*i` | 4 | Resource byte length |
| `5 + 10*N` | remaining | Concatenated resource payloads |

Therefore `absoluteOffset = 5 + 10*N + relativeOffset`. For example, Project 8
`02d89f19…/Contents/res.raw` has 96 entries, payload base 965, and size 126,824.
Resource 16 is ten language-code bytes at absolute offset 965; resource 17 is a
581-byte PNG at offset 975. No decompression or XOR is applied by the container
loader. Some binary resources may have their own internal encoding.

Primary loader evidence in `02d89f19…/Contents/z.class`:

- `b(String): byte[]` reads a `DataInputStream.readInt()` for `.raw`, then reads
  exactly that many following bytes.
- `a(int): DataInputStream` reads the unsigned byte count, matches a resource ID,
  reads its unsigned type and two `readInt()` values, skips the rest of the
  directory plus the resource-relative offset, and returns the positioned stream.
- `b(int): byte[]` computes the same directory-relative offset and copies the
  resource bytes. The type and length are retained separately.

The split Proving Ground representative `06fc12bb…/Contents/z.class` implements
the same layout in `j(String): byte[]`, `F(int): DataInputStream`, and
`H(int): byte[]`.

Observed resource types are:

| Type | Project 8 | Proving Ground | Verified payload behavior |
| --- | ---: | ---: | --- |
| `00` | 8,371 | 11,749 | General binary data, including PNG and empty resources |
| `02` | 49 | 20 | Nokia OTA basic-song streams; all ten distinct payloads decode and synthesize to PCM |
| `03` | 395 | 437 | Every supplied member is `MThd` MIDI |
| `06` | 0 | 5 | Every supplied member is `MMMD` SMAF |

Type is not an extension. The reader emits
`resource_017_type_00.png`, `resource_060_type_03.mid`, etc. IDs are padded decimal;
types are two-digit hexadecimal. A recognized signature/header is required for
`.png`, `.mid`, or `.mmf`; complete validated Nokia basic-song streams use `.ott`, and other members use `.bin`. The five SMAF members occur in
Proving Ground `7a90c4a5…/res5.raw`. Their outer `MMMD` size agrees with Yamaha's
file-chunk definition in the [SMAF 3.05 specification, section 4.1](https://img.atwiki.jp/mmfuta/attach/19/78/SMAF3.05.pdf)
(manufacturer-authored specification preserved on a third-party host).

The [Nokia OTA decoder](mobile-nokia-ota.md) accounts for all 69 type-2 records,
which occur in twelve packages. Static disassembly of each corresponding sound
class confirms the stored-type-minus-two dispatch to Nokia `Sound(bytes,1)`;
the type alone was not used to guess a codec. The ten distinct scores produce
841,092 PCM frames matching the independent preview reference exactly. Their
original bundle provenance remains in the OTA corpus golden.

The current reader intentionally requires the observed types, contiguous offsets,
unique IDs, and exact EOF because a generic `.raw` suffix has no discriminating
value. Detection also needs the `res.raw` / numbered `resN.raw` naming convention
at the application routing layer. Do not treat `table.raw` as an archive.

## `table.raw` bundle routing

`table.raw` starts with the same four-byte big-endian following-byte length, then
contains only two-byte pairs: `u8 resourceId, u8 bundleNumber`. There is no count
byte and no offset/size records. Bundle 1 means `res.raw`; higher numbers mean
`res<number>.raw`. Unlisted IDs default to bundle 1 in the loader.

In the split Proving Ground representative, `z.w(int)` loads `table.raw` and the
selected `res` file; `z.E(int)` walks the routing pairs and selects a bundle.

All 101 supplied routing tables validate. A bundle number of zero is used for
33 external MIDI files across six packages, with names `_XX.mid`, where `XX` is
the uppercase hexadecimal resource ID. These are present and have MIDI headers;
they are not missing bundles. Project 8 contributes three packages with six
external MIDI files each; Proving Ground contributes three with five each.
These packages omit the corresponding music bundle. Preserve each physical
bundle's extraction stem to avoid collisions when extracting multiple bundles.

## Binary language resources

Downhill Jam's `data/*.lang` is a sequence of Java `readUTF` strings: a two-byte
big-endian encoded-byte length followed by that many modified-UTF8 bytes. There
is no file count/header. All 13 files parse to exactly 122 strings and EOF.
Do not assume their byte lengths are Unicode character counts.

Project 8 / Proving Ground `sr.ini`, `sr_de.ini`, etc. are binary tables:

1. `u32` language count.
2. For each language, Java `readUTF` locale and `u32` absolute section offset.
3. At that offset: `u32` string count, another `u32` field not yet assigned a
   reliable semantic meaning, then that many records of `u32` string ID and
   Java `readUTF` text.

The Project 8 `z.a(int): String` loader reads this language directory and the
string IDs/text; the second section field is read and discarded on that path.
All 428 Project 8 and 348 Proving Ground `sr*.ini` files validated complete bounds,
unique string IDs per section, and exact EOF. They contain 114–119 and 113–141
strings respectively. Proving Ground also has two unrelated retail-note `.ini`
files, which are excluded from this parser. Text export is a separate follow-up.

## Downhill Jam geometry and other resources

Each of the 13 imported packages contains 256 `.mbac` files beginning
`4D 42 05 00`, 14 `.mtra` files beginning `4D 54 05 00`, ten `.track` files, five
BMP textures, and 99 PNG images. The standard music/effects vary in the alternate
`363edabd…` package noted above. There are 3,328 MBAC and 182 MTRA instances across
the collection; these are not 3,510 distinct assets.

The representative `1e3351f3…/Contents/ct.class` constructs
`com.mascotcapsule.micro3d.v3.Figure` from names with `.mbac`, and
`ActionTable` from names with `.mtra`. `am.class` constructs the API's `Texture`
with `.bmp` paths and a boolean flag. `f.class` also loads MBAC figures. The
manufacturer's [Sony Ericsson 3D graphics developer guidelines](https://manualzz.com/doc/977170/sony-ericsson-3d-graphics-developers-guidelines)
(preserved copy) describes these resource/API roles. This is separate from
Neversoft console mesh or animation formats.

The `.track` files contain readable references to geometry but have no common
archive signature; they are game-specific scene/gameplay records. `bi.a(String,
bi): int` is a loader entry point referenced by tutorial-track loading. No
complete track layout is asserted here. The subsequent [Mascot Capsule
audit](mobile-mascot-capsule.md) accounts for all 256 distinct model and fourteen
action payloads, including every vertex, polygon, bone and animation key.
Production model/animation export and track composition remain open.

## Representative package identities

All paths are relative to `Sample/Builds`; each variant directory contains
`original.jar` and `Contents/`. Full provenance is in the catalog and census.

| Use | Variant directory | Package SHA-256 |
| --- | --- | --- |
| Downhill Jam reference | `Tony Hawk's Downhill Jam (J2ME - Variants)/Variants/1e3351f3dbe14b5def750b977a2b6df78b2a114b1ace68cf976dc82994ee4c04` | `1e3351f3dbe14b5def750b977a2b6df78b2a114b1ace68cf976dc82994ee4c04` |
| Downhill Jam alternate music | `Tony Hawk's Downhill Jam (J2ME - Variants)/Variants/363edabdd069c0505b4d1d688d00a230895e45efc02576d2b35d2112a1b069aa` | `363edabdd069c0505b4d1d688d00a230895e45efc02576d2b35d2112a1b069aa` |
| Project 8 monolithic | `Tony Hawk's Project 8 (J2ME - Variants)/Variants/02d89f19a3f890f851ab06b1fe42b8be770e15b2dfe13305d8b767a2c730f4b6` | `02d89f19a3f890f851ab06b1fe42b8be770e15b2dfe13305d8b767a2c730f4b6` |
| Project 8 external MIDI | `Tony Hawk's Project 8 (J2ME - Variants)/Variants/52ef40c37dfc153a9c2e419b6fb8a08dc5f70eec9c7396a8c91445319b5ba2f8` | `52ef40c37dfc153a9c2e419b6fb8a08dc5f70eec9c7396a8c91445319b5ba2f8` |
| Proving Ground split | `Tony Hawk's Proving Ground (J2ME - Variants)/Variants/06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e` | `06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e` |
| Proving Ground SMAF | `Tony Hawk's Proving Ground (J2ME - Variants)/Variants/7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1` | `7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1` |

## Implementation boundary

[J2meResourceArchive](../../src/NeversoftMultitool/Core/Formats/Archives/J2meResourceArchive.cs)
implements validated resource listing/extraction, absolute source offsets,
signature-based naming, empty entries, and cancellation. It preserves bytes.
Standard image viewers and MIDI tools can consume the extracted standard assets.
The shared archive filesystem and Texture tab traverse JAR → resource bundle.
The [standard-image integration](mobile-standard-images.md) adds PNG/BMP previews
and PNG export through the Texture tab and `image` CLI command. Container and
standard-image support do not implement gameplay, original asset names, proprietary sprite
rendering, level geometry, MBAC/MTRA decoding or SMAF synthesis. Type-2 Nokia
tones now use the integrated OTA reader and portable audio synthesizer.
Treat those as separate format work, not failures of bundle extraction.
