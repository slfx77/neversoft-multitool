# Zodiac S3D rigid rotations and frame anchors

This is a static analysis of the imported Zodiac THPS4 package. No game code
was executed. The model bytes are the same six S3D06 payloads used by THPS4 GBA;
the conclusions here are gated to their Zodiac consumer and those exact
payload revisions. Existing GBA exports retain their own behavior.

The `ARMZ` resource in `Tony Hawk 4.prc` decompresses to image SHA-256
`d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7`.
All code offsets below refer to this decompressed image. The decoded
`modldata.lvc` has SHA-256
`8b20e9e22a1c902f7e8836d9fd38aff03f049ed529659a4158a4033a1c888ea3`.
The loader at `0x5CD74–0x5CE28` loads that bank and rebases its six offsets into
the runtime directory at `0x94AB4`.

## Frame reader and rotation construction

Thumb function `0x8F424` chooses a physical frame using the stored frame stride
and frame-pool pointer. At `0x8F462–0x8F478` it copies the first three frame
bytes to descriptor fields `+0x54..+0x56`. For each static part it copies the
part record's XYZ bytes to descriptor `+0x6B + 3*part`, then decodes its packed
rotation word at `0x8F4E6–0x8F504`:

```text
A = sign10(word bits  0.. 9) * 4
B = sign10(word bits 10..19) * 4
C = sign10(word bits 20..29) * 4
```

The result is a signed halfword triple in units of 4096 per turn. The top two
word bits are zero in every supplied rigid record. There is no fitted axis
selection: call `0x8F516` passes this triple to Thumb matrix constructor
`0x87F8C`, which starts with a Q30 identity and invokes these native routines:

| Input | Native routine | Updated rows, using their previous values |
| --- | --- | --- |
| B | ARM `0x4100` | `row0 = cos*row0 - sin*row2`; `row2 = sin*row0 + cos*row2` |
| A | ARM `0x4064` | `row1 = cos*row1 + sin*row2`; `row2 = -sin*row1 + cos*row2` |
| C | ARM `0x41A4` | `row0 = cos*row0 + sin*row1`; `row1 = -sin*row0 + cos*row1` |

Each pair of signed products is summed in 64 bits, then shifted right by 30.
In a conventional row-major matrix acting on column vectors this is
`Rz(-C) * Rx(-A) * Ry(-B)`. Angles in that expression use the units above.

ARM lookup `0x426C` uses the angle's quadrant and a 1025-entry quarter-wave
table. Its global pointer at `0x90984` resolves to image offset `0x91194`.
All 1025 signed Q30 entries exactly equal
`floor(sin(index*pi/2048) * 2^30)`. Their little-endian byte SHA-256 is
`160e4a1fb7ffa203484018ea86b99c7dabba564e5a34bc253f44572a53eb302c`.
The proposed reader regenerates this mathematical table and verifies that
digest before applying the source policy.

## Application to vertices and anchors

The native renderer closes the remaining sign and order questions:

- `0x7E1F0–0x7E208` constructs the camera/model matrix. The native matrix
  multiplier resolves through `0x7E858`, Thumb `0x8814C`, and ARM `0x3D5C`;
  it multiplies row-major left times right with Q30 products.
- `0x7E2B8–0x7E410` reads descriptor `+0x54..+0x56` as **signed bytes**,
  transforms them with the camera/model matrix, and subtracts the result from
  the common viewport center. These are the frame's XYZ anchor.
- For a static part, `0x7E648–0x7E660` multiplies camera/model matrix times the
  part matrix. `0x7E670–0x7E7D8` transforms its signed XYZ translation with the
  camera/model matrix and adds it to the common center.
- `0x7F89C–0x7F998` consumes each source vertex as three signed bytes, transforms
  it with the selected matrix and adds that part's projected center.

Thus the unprojected model-local coordinates are:

```text
morph part:  vertex - signedFrameXYZ
rigid part:  partMatrix * vertex + signedPartTranslation - signedFrameXYZ
```

The original fourth frame byte remains opaque. It is zero in all 5946 supplied
frames, and the traced pose reader does not consume it. All four bytes are
retained verbatim; there is no invented fourth component or root-motion track.
This model-local export precedes the native viewport's integer rounding and
byte packing. It does not claim native framebuffer reproduction or world to
baked-plane alignment.

## Independent reference and bounded implementation

`tools/research/mobile-native/inspect_zodiac_model_poses.py` reads the original
PRC and bank, asserts their source hashes, reproduces native integer row
operations and checks every matrix against a separate NumPy analytic Euler
product. It writes code-range hashes, optional static disassembly, full-frame
Q30 coordinate digests and representative exact coordinate arrays:

```text
python tools/research/mobile-native/inspect_zodiac_model_poses.py \
  --binary-directory output/mobile-zodiac-model-pose-reference \
  --disassembly output/mobile-zodiac-rider-research/source-proof.txt
```

The census covers six models, **5946 physical frames** and **11688 rigid
records**. There are **5941 frames with nonzero XYZ anchors**. The greatest
matrix-component difference from the independent analytic product is
`3.905982204344127e-9`, accounting for native Q30 truncation.

| Model | Physical frames | Nonzero-anchor frames | Corrected Q30 position SHA-256 |
| --- | ---: | ---: | --- |
| 0 | 5844 | 5841 | `b3ab390c0e334a3a97076475b2fa32bcd951a58efeb36d50079e35c3f155aba7` |
| 1 | 26 | 26 | `899e072a33f1fd8e6e078517d8f32bf46384bbba20628efff945e235430e3c81` |
| 2 | 1 | 0 | `dbf8e206411d6616939d3293250cf89b53324729244febaa632d9f1f766ff07d` |
| 3 | 25 | 25 | `95b012c1b161f95d9e3fb1e814444dcc99ef307ef0ae55158a8942d4ba241e53` |
| 4 | 49 | 49 | `c1b177d81db67d16437377a3c6e3491452f6bb8a14eb6dd6138552019894936f` |
| 5 | 1 | 0 | `fe63c56246e2f5e9be5a2337fc912e1f4dc80b61c82434b25330cfd72d952015` |

Position digests concatenate physical frame order, part order, vertex order,
then XYZ as little-endian signed 64-bit Q30 values. They cover the model-local
positions before the existing GLB conversion `2*(x,z,-y)`.

The production slice is implemented: `ZodiacModelPose`
snapshots and gates the six exact payload hashes; optional internal pose readers
on the shared writers preserve ordinary GBA defaults. `zodiac-model` applies
the corrected positions to static geometry and morph targets for known Zodiac
payloads. Unknown payloads keep the existing translation-only fallback, explicitly
reported in metadata. Schema 2 introduced the complete four-byte frame headers in
physical-frame order and records the ARM/table source hashes.

S3D stores no normals. Static facet normals and animation base-pose normals are
generated from corrected geometry; existing morph targets carry position deltas
only, so animated lighting retains base-pose normals. The subsequent
[native outfit slice](mobile-zodiac-outfits.md) now selects all 36 full outfits,
190 boards, authored face masks and the two outfits' alternate 28-face/20-vertex
rigid part. Its schema 3 retains the same frame provenance. Individual clothing
and decal combinations, animation cadence and scene projection remain separate
gaps. Appearance and playback rate remain explicit export choices.

## Original pose-slice application validation

The coordinated net10 CLI/test build passed with zero errors and 23 warnings;
all 19 focused model-pose, export and command tests passed without skips. The
Windows build also passed with zero errors and eight warnings after the shared
workspace's concurrent WAD interface edits were complete.

The frozen application snapshot was exercised through
`tools/research/mobile-native/validate_zodiac_pose_export.py --run --dll ...`.
All twelve actual GLBs passed independent comparison: six static models,
rider clips 0/101/201, and clip zero for models 1/3/4, using an explicit 37
ticks/second export choice. At every exported source tick the verifier checked
all triangle corners and UVs against the independent Q30 pose arrays. This
covered **164667 posed triangle corners**, with a maximum coordinate difference
of `3.814697265625e-6` GLB units. All four embedded Hawk texture images matched
independently composed original palette pixels exactly.

All seven manifests were valid, including **41622 complete raw frame-header
comparisons**, exact source hashes and supported/applied profile flags. Every
exported S3D payload remained byte-identical and the original THSL archive hash
was unchanged. The report is
`output/mobile-zodiac-corrected-pose-smoke/validation.json`.

The actual rider clip 201 at exported tick 18 was rendered with Blender and
visually inspected: the textured rider, head and deck form coherent geometry
in the selected pose. The reproducible helper is `render_zodiac_pose.py`; its
output is `output/mobile-zodiac-corrected-pose-smoke/rider-clip201-tick18.png`.
This is a portable GLB preview with neutral viewer lighting, not a native
framebuffer comparison.

The subsequent outfit validation adds 232 actual exports and corrects the rider
face subset shown by the default command; see its separate
[completed validation](mobile-zodiac-outfits.md#completed-application-validation).
