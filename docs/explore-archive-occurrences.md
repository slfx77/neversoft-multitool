# Explore archive occurrences

`ExploreArchiveSource` assigns an optional `AssetReference.OccurrenceId` to each
original archive-table slot. The opaque token contains the versioned prefix
`nmt-archive-entry-v1:` and an invariant eight-digit lowercase hexadecimal
ordinal. It is stable when the same source table is reopened. Filtering does not
renumber slots, and `AssetReference.Path` retains the original logical path under
the existing slash-normalization rules. Names, localized labels, filtered row
positions and source generations are not occurrence identities.

The source captures original entry references and names before exposing its
borrowed backend. Its cached reference-identity ordinal lookup serves both
`Owns` and `GetReference(ArchiveAssetSource)`. A second adapter over the same actual
filesystem is admitted; another filesystem or copied entry object is rejected.
If the same object occupies multiple original slots, `GetReference` cannot infer
one and rejects the ambiguity. Enumeration still identifies each explicit slot.
Reordering or replacing an exposed list element cannot rebind a captured ordinal.

Occurrence-qualified reads resolve the original entry, validate the token and
logical path using the source's existing path comparer, and use the existing
archive `OpenRead` implementation. Malformed, unknown and noncanonical tokens
never fall back to path lookup. A mismatched path is rejected even if it exists
elsewhere in the archive. Renaming an original entry after capture is also
rejected. Legacy two-argument references retain first-wins path lookup; detached
raw-ROM sources continue to enumerate path-only references and reject archive
occurrence selectors.

This index protects table/identity correspondence. It does not freeze archive
bytes, companion files or other mutable entry metadata. Callers retain the exact
`BrowserLease` until returned streams are disposed and do not mutate entry
metadata during reads. Existing cancellation, archive retirement, raw-range
streaming and format-specific decompression remain in their existing owners.
Nested child filesystems remain distinct sources; their entries cannot be
qualified as entries in their parent merely by reusing a filename.

The focused source review is
[archive-occurrences-v1.json](complexity/archive-occurrences-v1.json). Sixteen
new portable cases cover real synthetic WAD duplicates and payloads, normalized
and case-variant paths, original ordinals after filtering/reopening, legacy reads,
filesystem/entry ownership, malformed and mismatched IDs, entry-name mutation,
caller cancellation, leased source replacement, raw ROMs, list mutation and
repeated-object ambiguity. These new cases are UNRUN at this source checkpoint;
syntax/hash review is not compilation or execution. Private archive/poster
integration, GUI acceptance and persistent-cache validation require separate
evidence from their actual adapters and built payloads.
