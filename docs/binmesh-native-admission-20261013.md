# RenderWare native topology and multi-part rest skins

This component extends the existing native DFF adapter. The application remains
on exact Shared `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`. Exports retain their
existing geometry and animation paths.

## Implementation

- Retain complete BinMesh list/strip declarations, including original material
  batches and indices. Validate byte extents before allocating from counts.
- During native preparation, map every oriented triangle occurrence to original
  prepared corners, preserving duplicate multiplicity, cyclic orientation,
  strip parity through degenerate connectors, and source draw order. Copy native
  indices without mutating compatibility vertices, normals or skin influences.
- Check topology only during native admission; ordinary parsing retains the
  bounded declaration without building a second topology map.
- Admit multiple skinned atomic occurrences only when each original palette
  exactly matches the prepared skeleton. Check all geometry/material offsets,
  per-corner influences and material-local normal votes across occurrences.
  Differing palettes, repaired arrays and unresolved effects still fall back.

Repeated nonempty material batches, unsupported cross-draw blending order and
source triangles removed by compatibility preparation remain outside this
adapter. They are remaining implementation work, not evidence of malformed data.

## Actual THPS3 PS2 sources

Only the two existing hash-pinned SKN fixtures were inspected. No broad corpus
sweep, GUI interaction or game-engine execution was performed.

| Source geometry | Source triangles | Strip indices | Oriented matches with continuous parity |
| --- | ---: | ---: | ---: |
| `skater_m.skn`, geometry 0 | 348 | 559 | 314 |
| `skater_m.skn`, geometry 1 | 2,188 | 3,491 | 1,308 |
| `bird_b.skn`, geometry 0 | 62 | 137 | 41 |

The unordered triangle/material multisets match. Winding does not match under
either continuous parity or a diagnostic reset after degenerate connectors.
Neither interpretation establishes the PS2 engine's behavior. Preserve the
existing presentation until that behavior is established; do not flip triangles
to force a comparison to pass.

The librw reimplementation documents and implements
[strip-winding correction](https://github.com/aap/librw/blob/master/src/geometry.cpp)
for some meshes. That is useful comparison evidence, not a THPS3 runtime oracle.
Its [atomic MatFX reader](https://github.com/aap/librw/blob/master/src/matfx.cpp)
enables effects for a nonzero integer; the three observed atomic payloads here
are exactly four zero bytes. No corresponding native allowance is added by this
component.

The real files also carry Neversoft material/geometry/atomic extensions, morph
metadata, HAnim bit `0x8`, and parent-extent discrepancies. At this topology
checkpoint the DFF reader discarded the Neversoft material extension. The
[following material component](neversoft-material-payload-20261013.md) reuses
BSP's bounded alpha/FIX decoding while preserving DFF's existing alpha policy.
Those raw fields do not establish the complete material layout or effect.
The HAnim flag and extent discrepancies still need source-specific evidence.

Exact hashes, offsets, bytes and both diagnostic parity comparisons are retained
in `TestOutput/dff-real-skin-source-20261013/observations.json`. These observations
do not establish native skin rendering acceptance.

## Qualification

The corrected focused run passes 194 executed cases, including 31 new BinMesh
and 11 new multi-atomic cases. One existing explicit corpus test is not run.
The cases cover source batch ordering, duplicate triangle occurrences, cyclic
corners, strip connectors, cancellation and retry, malformed counts, original
skin influences, shared palettes, and rejection of repaired second atomics.

The first run's two failures exposed an old test helper that fabricated UVs
absent from its parsed source. Those cases now use production normalization;
their positive expectations and the source-correspondence checks remain intact.
The corrected Full locked portable and Windows builds pass with 921 and 311
warnings respectively and zero errors. Compared with the preceding rest-skin
checkpoint, neither build introduces warning identities or changed-file
diagnostics. Existing warning debt and NuGet vulnerability-feed lookup failures
remain. The exact source, locks, Shared pin and inherited staging are unchanged
through qualification.

The source-bound receipt is
[`nmt-binmesh-native-admission-20261013.json`](../../Multitool.Shared/docs/validation/nmt-binmesh-native-admission-20261013.json).
Native GUI/GPU acceptance, real-game plugin integration and complete animated
conversion remain open.
