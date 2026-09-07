# Independent mobile asset audit notes

This is an evidence and limitation audit, recorded after the Project 8 and
Proving Ground timed-sprite integrations. It is not a second completion tracker;
the current [parity table](mobile-parity.md) and
[checkpoint](mobile-implementation-checkpoint.md) own integration status.
Historical statements in validation logs describe their original test batch.

## Corpus boundaries and outstanding source data

The imported scope contains 197 intact J2ME packages plus one N-Gage and one
Zodiac release. The J2ME distribution is Project 8 88, Proving Ground 76,
Downhill Jam 13, American Wasteland 11, Underground seven, THPS4 one and
Underground Level Pack one. Package counts are not distinct-engine counts:
the eleven THAW packages resolve to two joined resource payloads, and the
Underground collection contains five Screen variants plus two GameMIDlet
releases. Source-class gates retain the differences between callers.

Two damaged carriers remain quarantined: THAW `cfd85b5a…` has a failed
`game.9` CRC, and DHJ `8939c3da…` has an unsupported/malformed archive. The
catalog does not treat them as imported evidence. Underground 2 J2ME has no
supplied sample; Level Pack is a separate title. Disney remains deferred for
this pass; VERT and unofficial MeBoy packages are excluded. The unrelated
Tony Jaa archive is not a Tony Hawk game.

The [THPS4 Java source](mobile-thps4-j2me.md) reads one unsigned count followed
by exactly four signed bytes per BOX record. Seven of fourteen supplied BOX
sets contradict that length. The valid seven export 230 sprites, 64 sequences
and 536 steps. The inconsistent sets are rejected with their original bytes
preserved; repairing presumed line-ending transformations would invent data.

[Project 8](mobile-p8-animation.md) preserves the authored nonmonotonic clip-28
tail and its undefined selected-phase endpoint. The unauthored mode-1 branch
is not silently substituted. [Proving Ground](mobile-pg-animation.md) likewise
preserves clip 24's undefined normalized phase 65535. Its native timed path
cannot reach that phase: requested phases have a zero low byte, and mode-zero
wrapping retains it. The independent interval audit checks all 1,343,234
authored action states without rearranging source keys.

Nine [N-Gage PLATFORM references](mobile-ngage-scene.md) name absent models.
All nine lack the native startup-create flag and ordinary incoming links.
They are retained unresolved, but are not missing geometry in the exported
authored startup selections. Computed later gameplay activation is not inferred.

## Export fidelity versus absent decoders

The final audit found no additional required authored scene, rider, audio or
prerecorded-video slice after the Zodiac pedestrian integration. It also
identified six auxiliary Zodiac font/icon members with a distinct format;
their decoder and actual export comparisons now pass. Source recovery is
recorded separately below.
The following qualifications concern declared rendering or selected state,
rather than lost original asset records:

- P8/PG cached images have exact pixel comparisons. Directly rasterized
  triangle boundaries retain a documented portable edge-coverage policy.
- Zodiac model previews preserve native transforms, UVs, ordering and
  occlusion choices. Their documented affine raster policy does not reproduce
  the device's optional texture enhancement and lighting paths.
- DHJ exports preserve source material flags, normals and UVs. Portable glTF
  alpha approximations do not reproduce the native Mascot Capsule lighting,
  specular and additive/subtractive framebuffer operations.
- N-Gage scene exports preserve explicit startup selections and saved rigid
  transforms. The shared PS1-style preview policy is not a hardware
  framebuffer comparison or a gameplay event/traffic simulation.
- [MIDI](mobile-midi.md) explicitly selects a SoundFont and FluidSynth library,
  retaining events and any instrument substitution. [OTA](mobile-nokia-ota.md)
  and [SMAF](mobile-smaf-fm.md) use declared portable synthesis models with
  independent PCM references; native performance controls and voices remain
  available in metadata.
- THAW multipart bundles can be recursively unpacked and opened from
  `game.0`. Direct multipart nesting inside a JAR's virtual browser remains a
  workflow limitation; it does not prevent the complete graph/art exports.

Menu reconstruction, HUD interpretation, runtime character-map selection and
gameplay replay simulation are distinct from the current authored-asset export
contract. The dedicated commands provide the selected state and original
resource relationships without silently selecting a gameplay branch.

## Prerecorded-video applicability

The title-specific source/resource censuses close the supplied video inventory:
[early Java engines and THAW](mobile-jamdat.md),
[THPS4 Java](mobile-thps4-j2me.md), [P8](mobile-p8-video-audit.md),
[PG](mobile-pg-animation.md#prerecorded-video-applicability),
[DHJ](mobile-dhj-animation.md#prerecorded-video-applicability), and the
[native carriers](mobile-native-video.md). A missing `VideoControl` string
alone is not the evidence; these audits also account for proprietary records
and their consuming source paths.

The ten N-Gage REC files and 21 embedded Zodiac movie-menu records contain
controller-input replays. They are not prerecorded video requiring a codec.
DHJ's opaque twenty-byte model/action footers and incomplete MPEG fragments
remain preserved; the usable MPEG audio stream is identified separately.
This conclusion covers the supplied originals, not every historical handset
edition or missing package.

## Native fonts: independent follow-up

All nine N-Gage FNTs use the existing paletted format. The real `fnt` command
and independent reference agree on every stored metric, palette, extent and
RGBA pixel: 285 glyphs, 56,648 consumed source bytes, 103,264 glyph pixels and
18 PNG/JSON outputs. Both native carriers and the extracted font copies remain
unchanged. See [the detailed N-Gage result](mobile-ngage-assets.md#bitmap-font-reuse),
`validate_ngage_font_export.py` and `output/mobile-ngage-font-validation.json`.
The export's default null character maps and PS1-derived fallback metadata are
explicitly distinguished from proven N-Gage runtime text behavior.

The six Zodiac font/icon members fail both existing `FntFile` layouts;
`mobile_font_parity_probe.py` preserves their exact headers and hashes. The
new `zodiac_font_reference.py` source recovery was independently reviewed
against the exact ARM ranges under `output/mobile-zodiac-font-research`:

- ARM `0x14F0` emits `(opcode & 127)` repeat bytes or `(opcode & 127)+1`
  literal bytes. Exhausting the declared output exits immediately. A clipped
  final literal consumes only emitted bytes; a repeat consumes its operand
  even for length zero. All ten supplied streams end exactly; passing synthetic
  checks cover the source-proven clipped/zero cases.
- The loader at `0x863D4` uses the file's first word to locate the second
  stream and starts the first at byte four. Metadata is 520 bytes. Its
  advance transformation is `min((raw >> 1) & 127, 8)` over all 256 entries.
  Space receives another right shift by one in the drawing caller.
- `0x85B38` binds raw byte codes through metadata `8+code`, multiplies the
  selected glyph by stride byte zero and routes 16×16 row-major pixels.
  `0x7AED8/0x7AF14` select low then high nibbles, with row stride `width/2`.
- `0x865DC` selects the first matching icon mapping. Its one-based return is
  decremented and shifted by nine by the drawing caller, selecting 512-byte
  RGB565 icons. The native logical pen advances by nine for an icon.
- Both direct-pixel key loads bind ARM literal `0x7B250 = 0xF81F`.
  `0x7CC10` converts source RGB555 into RGB565 with a zero low green bit.
  All nine level descriptors bind palette `0x92198`. Style literals at
  `0x86284/88/8C/90` select banks 4/3/1/2, alongside explicit bank zero.

The independent Zodiac reference accounts for 357 physical glyphs, 1,785
palette/glyph images, 18 icons and all 42,599 original font/icon bytes. This
section records source-review results; production integration and actual CLI
validation belong to the current checkpoint.
