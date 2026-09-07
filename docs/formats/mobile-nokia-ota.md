# Nokia OTA tone playback

`NokiaOtaAudio` reads the supplied Nokia basic-song streams and produces mono
PCM16 at 22,050 Hz. The Audio tab supports previews, duration and WAV export;
the existing `audio` command accepts `.ott` files and recognizes the same
content in its supported mobile carriers. No phone, Java application, external
synthesizer or instrument-bank installation is required.

```powershell
NeversoftMultitool audio path/to/Contents/THUG -o TestOutput/THUG/audio
NeversoftMultitool thug-gamemidlet path/to/Contents --embedded-audio -o TestOutput/GameMIDlet
NeversoftMultitool audio TestOutput/GameMIDlet/audio -o TestOutput/GameMIDlet/wav
```

The embedded option preserves the three constant-array payloads as original
OTT files and writes class SHA, field, bytecode offsets and cue-ID provenance.
It accepts the two audited GameMIDlet class revisions: 1.53 reports its loose
MIDI route; 1.68.0 contains the Nokia arrays. See [GameMIDlet media evidence](mobile-jamdat.md).

## Musical interpretation and preview policy

The parser follows Nokia's [Smart Messaging 3.0 specification, section 3.6](https://www.scribd.com/document/655577912/sms3-0-0).
It reads Latin-1 basic songs, notes/rests, scale, tempo, volume and articulation
commands, retaining pattern definitions and references. Initial settings are
the specified scale 2, natural articulation, 63 BPM and volume 7. Finite pattern
repeat counts add plays; undefined references, reserved values, bad padding
and trailing bytes fail validation. Infinite repeats remain visible in the
parsed song but require a bounded playback selection before WAV export.
Other OTA command/song types are outside this supplied-carrier implementation.

Musical durations include dotted, double-dotted and triplet modifiers. Exact
rational arithmetic accumulates sample positions before rounding each boundary
to the nearest frame, including exact half-frame ties. This avoids drift from
rounding every note separately. Limits are 64 KiB of encoded data, ten minutes
of playback and 65,536 expanded note/rest events.

The encoded score does not prescribe a phone's oscillator or speaker response.
The tool uses a sine waveform, phase reset for each note, amplitude
`12000 * volume / 15`, and linear attack/release ramps of at most 44 samples.
Natural articulation sounds for seven eighths of the note, continuous for the
whole note, and staccato for half. These ratios and the envelope are explicit
preview choices, not measurements of a particular handset. Rests and zero
volume produce silence for the full authored duration. The Audio tab labels
this `OTA (synthesized)` and both UI and CLI expose the synthesis notice.

## Supplied tones and validation

| Source | Distinct tones | Note/rest events | Output frames |
| --- | ---: | ---: | ---: |
| Screen THUG intro, five original locations | 1 | 66 | 276,507 |
| Level Pack intro and bonus | 2 | 123 | 317,678 |
| GameMIDlet 1.68.0 `db`, `dc`, `dd` | 3 | 14 | 27,783 |
| Project 8 / Proving Ground type-2 resources | 10 | 253 | 841,092 |
| Total | 16 | 456 | 1,463,060 |

Project 8 contributes 49 stored tone records and Proving Ground twenty, across
twelve packages. Their ten distinct tones share the same exact OTA grammar.
`J2meResourceArchive` now assigns `.ott` after validating the complete score,
so nested JAR/resource-bundle Audio-tab browsing and ordinary extraction use
the existing OTA route. A type byte or three-byte prefix alone cannot rename
malformed data as a valid tone. Source IDs, types, offsets and original bytes
remain unchanged.

`inspect_ota_loaders.py` disassembles the twelve corresponding sound classes
without executing Java. Each loads the bundle payload and subtracts two from
its stored type; the zero case calls Nokia `Sound(byte[], 1)`. The resource
fallback also explicitly names `ott`. The separate type-four/WAV branch uses
format 5. For example, P8 package `04668905f46a…` has the type subtraction at
bytecode 55–60 and tone constructor at 163–169; PG `cfd3cd493d45…` has the tone
constructor at 227–234. Full class hashes, constructor contexts and original
member hashes are retained in the reproducible loader audit.

`inspect_ott.py` independently reads the bit grammar.
`inspect_ott_synthesis.py` adds Python Fraction timing, reconstructs the
embedded originals with the independent bytecode inspector, and compares
exported WAVs with NumPy synthesis. All sixteen actual CLI outputs matched every
PCM sample exactly on the validated Windows build; the comparison permits a
one-unit PCM rounding difference between math-library implementations.

```powershell
python tools/research/mobile-native/inspect_ott_synthesis.py --output output/mobile-ota-reference.json --materialize TestOutput/mobile-ota-input
NeversoftMultitool audio TestOutput/mobile-ota-input -o TestOutput/mobile-ota-wav
python tools/research/mobile-native/inspect_ott_synthesis.py --output output/mobile-ota-verified.json --compare-wav TestOutput/mobile-ota-wav
```

The committed `GoldenFiles/NokiaOtaAudio.json` records all 79 original source
locations, original hashes, decoded instructions and independent rational
timelines. Corpus tests check every command and every note boundary. Synthetic
tests distinguish repeat/reference semantics, defaults, triplet rounding,
pitch, volume, silence, articulation, malformed carriers and playback limits.

The final integration batch passed all 133 targeted tests with no skips.
Actual `--embedded-audio` exports from both GameMIDlet revisions preserved
all earlier sprite/image artifacts and source files. The three extracted
originals total 52 bytes; their subsequent WAV exports match all 27,783
independent PCM samples and every embedded-class provenance field.

CLI and GUI plan all OTA destinations before writing. Their shared protection
includes selected loose sources, outer archive carriers and adjacent original
files, including renamed tone carriers. Each WAV is staged and installed by
replacing its destination entry. Embedded-tone export uses the same whole-plan
source protection as GameMIDlet image and scene exports.
