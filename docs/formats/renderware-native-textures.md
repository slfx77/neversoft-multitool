# RenderWare texture declarations and native preview

This component retains the DFF texture struct and lowers supported declared
samplers into the existing Shared native model. It does not change GLB writers,
texture dictionary resolution, source leases, or compatibility rendering.

The source policy is deterministic **DFF-declared sampling** of the image already
prepared by the production companion resolver. It is not an engine texture-cache
or load-order model. A loaded RenderWare dictionary can keep its own sampler;
engine-specific dictionary precedence still requires TXD sampler retention and
independent runtime evidence.

## Retained source and admission

`RwMaterial.TextureSampler` is present only for an observed, bounded, exactly
four-byte texture struct. `RawWord` preserves all bits. Filter occupies bits 0-7;
U occupies bits 8-11; V occupies bits 12-15, with zero inheriting U. Filter zero
and U zero remain unresolved. Bit 16 distinguishes generated from authored mip
preparation for mip filters; it does not choose nearest versus linear filtering.

The parser retains ordinary compatibility names and reports malformed extents,
missing/unterminated name or mask records, unknown filter/address values,
reserved flags, separate masks and unsupported extensions. It never supplies a
sampler from the existing image defaults.

| Filter | Declared minimum / magnification | Current native adapter |
| --- | --- | --- |
| 1 | Nearest / Nearest | Explicit level-zero sampling |
| 2 | Linear / Linear | Explicit level-zero sampling |
| 3 | NearestMipmapNearest / Nearest | Retained fallback; mip provenance not connected |
| 4 | LinearMipmapNearest / Linear | Retained fallback; mip provenance not connected |
| 5 | NearestMipmapLinear / Nearest | Retained fallback; mip provenance not connected |
| 6 | LinearMipmapLinear / Linear | Retained fallback; mip provenance not connected |

Repeat, mirrored repeat and clamp are represented explicitly on each axis.
Border remains unsupported. Texture images may be deduplicated, while each
original material occurrence receives its own sampler and binding. Admission
requires correspondence with original material/name/color/GS metadata, a resolved
image and complete authored UVs. A manually inserted PNG does not establish
source completeness. Skin, animation, morph, active effects and the existing
unsupported source declarations keep their compatibility paths.

Shared can render mip filters and prepare mip chains, but the current NMT named
PNG resolver does not retain authored TXD levels or certify engine generation.
Therefore this adapter cannot admit mip modes merely because Shared has an enum
for them. Existing normalized lighting/alpha semantics are preserved; sampler
lowering does not establish complete game shading parity.

## Source provenance and revision limits

The bit layout and V inheritance follow the public RenderWare-compatible
[librw texture stream implementation](https://github.com/aap/librw/blob/18532c2e13efbc1aa43f0b00b4459831f9414de0/src/texture.cpp#L347-L425).
Filter/address values follow its
[texture definitions](https://github.com/aap/librw/blob/18532c2e13efbc1aa43f0b00b4459831f9414de0/src/rwobjects.h#L327-L365)
and [Direct3D sampler tables](https://github.com/aap/librw/blob/18532c2e13efbc1aa43f0b00b4459831f9414de0/src/d3d/d3ddevice.cpp#L194-L207).
The cache distinction follows
[conditional stream application](https://github.com/aap/librw/blob/18532c2e13efbc1aa43f0b00b4459831f9414de0/src/texture.cpp#L287-L397)
and [PS2 dictionary loading](https://github.com/aap/librw/blob/18532c2e13efbc1aa43f0b00b4459831f9414de0/src/ps2/ps2raster.cpp#L1922-L1951).
These are implementation references, not verification of every Neversoft engine.
No source code is copied from them.

The existing native material gate requires the supported 28-byte material
header. Older 16-byte materials and inherited surface properties are outside
this gate. Retaining sampler metadata does not broaden that revision boundary.

## Verification

The affected Full Release portable build passes (929 warnings, zero errors);
187 checks pass with no skips, including 28 sampler cases, 76 static DFF cases
and 23 explicit DFF parser/export cases. The Windows App-only build passes
(334 warnings, zero errors) against six unchanged qualified Shared references.
No changed-file warning signature was introduced. All six changed source/test
inputs are fixed, and the exact Shared pin remains `7f043f9a`.

Out-of-range texture structs/names now stop at the declared child boundary.
This deliberately hardens malformed input; well-formed compatibility names and
writers remain unchanged. The initial missing-test-import build failure and the
intermediate pre-admission-fix build are retained as historical receipts.

Actual native pixels, private-corpus sampler/rendering parity,
source replacement during image preparation and engine dictionary precedence
remain separate acceptance work.

## Thumbnail integration boundary

The current DFF thumbnail identity source refuses alternate companion searches,
while the production TXD preparation route requests one. That route still needs
bounded companion fingerprinting and a local DFF recipe revision before thumbnail
adoption. Compatibility fallback images and declined outcomes are not written to
the persistent PNG cache; no stale-cache collision was found for this checkpoint.
Model preview normalization and thumbnail integration remain separate gates.
