# Captured PAK browsing inputs

Raw PAK browsing retains the original main archive and selected PAB/MPK handles
for both metadata and member reads. Wrapped Deflate/LZSS browsing retains those
same inputs while decoded arrays remain weakly cached. Reloads use captured
handles and extents, preserving original platform naming and coordinates.

Existing parsers, complete raw admission, companion stubs, explicit and subtracted
companion offsets, and raw/wrapped empty-list behavior remain. Pending preparation
or reload work retires before original inputs; cleanup failures remain retryable.
The optional buffer owner preserves existing borrowed nested-buffer behavior.

Full combined portable/test and Windows builds pass; 139 affected cases pass,
including20 new source/lifetime cases. Existing assertions remain unchanged.
No component diagnostic is introduced. Global diagnostic debt remains open.
The Shared pin stays `2f7d09ae71113daf61503137d9f6fb747c2c5b64`.
Source hashes, built payloads, qualified gates and test counts are recorded in
canonical Shared `docs/validation/nmt-pak-capture-20261012.json`.

Native interaction, clean recursive/platform publication, other buffered readers,
advanced fidelity, quality/licensing and the full M1-M6/TB1-TB6 program remain open.
This source-lifetime batch does not claim complete Neversoft migration.
