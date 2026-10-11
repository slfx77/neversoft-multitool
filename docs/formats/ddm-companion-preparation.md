# DDM companion preparation

Ordinary and placed DDM preparation use the same scoped DDX capture backed by
Shared's owning snapshots. Loose and archive inputs retain their existing
companion precedence, occurrence selection, catalog validation and first-wins,
case-insensitive lookup. The original DDX cursor closes before LIT lookup and
material preparation. A malformed unused range still rejects the companion.

Only requested first-wins DDS payloads become byte arrays. The existing geometry
and material preparation owns the decoded PNG bytes in the returned document.
The scoped dictionary, snapshot and cursor do not escape preparation.

`DdmNativeSource.DdxTextureNames` replaces the application's previous
`DdxTextures` dictionary. This is a deliberate source-model contract change:
the complete independent texture-name catalog is retained, while unused encoded
payloads are no longer retained. A missing DDX yields null; a present empty DDX
yields an empty catalog. The prepared document supplies the used textures to
native preview, GLB and Blender paths. No production reader consumed the previous
raw dictionary.

Custom and thumbnail-observed sources preserve their byte-based fallback and
complete DDX identity transcript. The primary DDM remains byte-parsed. Snapshot
staging bounds its memory scratch space and can spill to disk; it does not impose
a total conversion-memory or total snapshot-size budget. Requested DDS arrays,
decoded PNGs, parsed geometry and catalog metadata still require memory.

Cancellation is checked during capture and texture-range reads. Existing
synchronous geometry and DDS-decoding loops do not check it internally. The
scope prevents canceled preparation from publishing a document.

Capture and retirement preserve the original exception and existing retry-owner
markers. Mesh preview workers capture them before cancellation and stale-request
filters; thumbnail and admitted batch/PNG/GIF exports transfer them before error
normalization. Existing ordered owners retire failed prerequisites before the
original source lease. Failed prerequisites await explicit retry; a settled
export-action failure remains observable first without poisoning later retries.
Projection is cached per original exception after its markers are complete;
reference deduplication applies inside that graph, not across distinct failures.
Native failure/replacement/reentry, preview task faults, cancellation callback
latches and wider private-corpus/storage acceptance remain open.

Focused checks cover independently encoded textured DDM/DDX inputs, real loose
files, local archive selection, prepared PNG and actual GLB readback after input
retirement, complete catalog semantics, unused malformed ranges, source failures,
override precedence, cancellation and thumbnail identity. These checks do not
establish native rendered parity or the full private-corpus acceptance gate.
