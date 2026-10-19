# Audio artwork input retirement

Audio thumbnails now use the pinned Shared retained-operation owner, replacing
their private cleanup list and direct exception-marker scan. Nested native
cleanup failures retain their prepared file and exact source lease in dependency
order. Explicit disposal retries unfinished cleanup. A pending cleanup failure
still stops new artwork preparation, preserving bounded failure admission.

Eligibility, the 128 MiB archive staging ceiling, original occurrence identities,
decoder ordering, artwork metadata, music-note fallback and localized diagnostics
are unchanged. The existing worker gate still serializes preparation.

The final Full Release Windows build passed with 289 warnings and zero errors,
no diagnostic in this component, and an actual source/PDB binding to the built
application. The earlier 291-warning build and its binding are retained; its two
new brace/type findings were corrected. This Windows-only extraction changed no
portable source, so unrelated portable test cohorts were not repeated.

Actual native artwork failure/retry, source replacement, gallery interaction and
broader application acceptance remain open. The Shared pin is unchanged.
See the [receipt](validation/audio-artwork-retained-ownership-20261019.json) and
the scoped callable review for exact hashes and limits.
