# Native rest skins and nested GOB inputs

Starting point: `ecc70b161c4e3887b135f9f6e13f74df9c9444c8`, with unchanged
Shared pin `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`.

## Implementation

Nested GOB admission now captures the selected archive occurrence through
Shared's bounded snapshot implementation. It retains primary-before-companion
reading, same-directory GFC lookup, entry identities and the existing chunk
decoder. NDS mesh/texture CLI commands forward streaming reads and retain
child-before-parent cleanup, including retryable failed admission. GUI scanners
reach the same reader through their existing source ownership.

Capture uses bounded managed copying and temporary disk proportional to the
encoded GOB. GFC bytes, parsed tables and per-chunk decoder allocations remain.
The synchronous seekable, int-sized input boundary and byte-array compatibility
APIs remain. Callers retain their source lease and drain reads before disposal.
CLI cleanup markers provide in-process retry ownership, not persistence across
processes.

The Models rest-preview route now has a separately admitted DFF skin adapter.
One complete atomic and palette can use Shared's existing native scene contracts,
retaining four original influence slots, inverse binds, HAnim identities and the
separate Z-up-to-Y-up root. Source weights are never normalized or pruned. The
existing native weight, normal, texture and material limits still apply.

Malformed or extended Skin PLGs, unknown plugins, singular binds, incomplete
arrays, unsupported palette mappings, morphs and clips retain compatibility.
RenderWare's matrix padding words remain padding. Existing static admission is
unchanged. Matching animation clips continue through the existing animation
preview; this increment covers rest/static preparation and eligible thumbnails.

## Acceptance

Full locked Release builds pass: portable 921 warnings / zero errors and Windows
311 warnings / zero errors, with no new warning identities or changed-file
diagnostics. All 210 executed tests pass; seven explicit corpus cases were not
run. All 18 new skin and 15 new nested-GOB/CLI ownership cases pass. They exercise the portable evaluator used by
native preparation, independent GLB skin matrices, source slots and normals,
bounded capture, companion identity, cancellation, disposal and cleanup retry.
The first portable pass also passed its tests, but reported 37 new analyzer
findings. The final pass follows their scoped correction; admission, tolerances
and test assertions are unchanged. The sole new analyzer exception documents
why an affine matrix's structural border uses exact equality.

Source and lock hashes remained unchanged during final qualification, and the
inherited index was preserved. GOB runtime/tests are committed in `c75625f2`.
This is a qualification of scoped changes in the existing checkout, not a
clean recursive checkout or release publish. The source/payload hashes and
explicit not-run cases are retained in the canonical
[combined receipt](../../Multitool.Shared/docs/validation/nmt-native-skin-nested-gob-20261013.json).

Native skin admission is demonstrated by authored fixtures only. Both inspected
hash-pinned THPS3 PS2 models (`skater_m.skn` and `bird_b.skn`) retain compatibility
because their topology/plugins are not represented by this profile. Their
refusal checks do not establish real-game native rendering parity.

The next native-admission work is source-qualified BinMesh (`0x050E`) topology
and atomic MatFX (`0x0120`). BinMesh list/strip data must be decoded and compared
with the retained oriented triangles and material assignments before treating
it as redundant. The current evidence does not establish that MatFX is inert.

No native GUI interaction, GPU capture, release publish or other-platform run
is included. Existing diagnostic debt and the broader migration remain open.
