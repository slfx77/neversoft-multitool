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

The sampler checkpoint at `2f6f89da` passes its Full Release portable build (929 warnings, zero errors);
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

## Thumbnail preparation

The same-read observer now fingerprints the ordered stem, suffixes and directory
policy, followed by the exact returned bytes or absence. The original resolver
keeps same-stem and LOD base-stem ordering, loose-file precedence, archive-local
ownership, duplicate ambiguity and nearest-preceding PAK fallback. Fallback uses
the original archive source. Finalizing a key does not reopen any input.

Only the DFF recipe changes to declaration-sampler/observed-companion v2; DDM
recipes and exact-name transcript bytes stay unchanged. Search metadata is bounded
to 256 fields per list and 64 KiB per request; existing 128 MiB individual and
192 MiB aggregate payload checks stay. Payload admission still occurs after the
original reader allocates its array, and synchronous discovery is cancellable
only at its existing boundaries. Explicit texture files, build-tree searches and
existence-only decisions cannot bypass the observer.

The current companion component passes Full Release portable runtime and Windows
App-only builds (314/334 warnings, zero errors) and a tests-only build (620 warnings,
zero errors) against the fixed portable runtime. All 111 focused checks pass,
including a tiny independently encoded textured DFF/TXD through the production
parser, resolver, adapter and decoded PNG pixel assertions. One existing resolver
regex diagnostic remains; no scoped warning was introduced.

The transcript proves consumed image content and original lookup policy. It is
not a separate provenance ledger for the selected companion occurrence. Native
thumbnail pixels, source replacement and wider private-corpus parity remain open.
[Companion evidence](../../../Multitool.Shared/docs/validation/nmt-dff-thumbnail-companions-20261011.json).
