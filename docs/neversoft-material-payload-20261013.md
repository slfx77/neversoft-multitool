# RenderWare material payload reuse

BSP and DFF now share the bounded reader for the two previously supported
Neversoft material alpha/FIX bytes. DFF retains these fields through the existing
normalized material metadata instead of discarding them. Exact Shared
`8e7fe705633ae390a5d8cc657ba3fdddcb800bf8` is unchanged.

The reader examines the first complete material extension and retains the last
complete qualifying plugin within it. Material-list, material, extension, plugin
and physical-input bounds prevent borrowing bytes from a sibling. Short or
unknown declarations do not overwrite prior complete values. Texture and atomic
extensions with the same identifier have different layouts and are not read as
materials. BSP retains its existing post-texture traversal policy.

DFF still chooses opaque, cutout or blended output from texture/material alpha.
Raw GS fields alone do not represent its full blend/depth state and therefore
do not override that policy. BSP's existing GS blend behavior is unchanged.
The native adapter continues to reject unrepresented plugin semantics.

## Qualification

Portable qualification passes 219 executed cases, including 30 new cases and
both exact real-source fixtures. Thirteen existing explicit corpus cases are
not run. New cases cover nested extent limits, first-extension and duplicate
ordering, nonmaterial owners, earlier native refusals, metadata propagation and
unchanged DFF alpha classification. The real fixtures retain their original
raw values and their native compatibility fallback.

The Full locked portable and Windows builds pass with 921 and 311 warnings
respectively and zero errors. Neither build introduces warning identities or
changed-file findings. Existing warning debt and NuGet vulnerability-feed lookup
failures remain. Source hashes, locks, exact pin and inherited staging are
unchanged through qualification. Terminal evidence is retained in canonical
`Multitool.Shared/TestOutput/nmt-material-alpha-20261013`; the tracked receipt is
[`nmt-material-alpha-20261013.json`](../../Multitool.Shared/docs/validation/nmt-material-alpha-20261013.json).

The new reader uses constant auxiliary space and scans only examined chunk
headers; byte extraction is constant time. This is raw metadata preservation,
not completed Neversoft effect interpretation, native pixel acceptance or
animated conversion qualification.
