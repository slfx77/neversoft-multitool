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

## Selected PS2 skin program candidate (2026-11-17)

The application now has a separate source-qualified slot-zero draw route for the
known library `0x310` PS2 skin layout. This is a development candidate; the earlier
qualification above does not qualify these changes. Original model/animation
rendering acceptance remains open until permitted native checks finish.
Ordinary DFF export and its legacy PNG/color policy are unchanged.

The complete feature and grouped corrections pass Full analyzer builds for both
application targets and the tests, followed by 437 focused cases with no failures
or skips. All 17 introduced diagnostics are cleared; 89 warnings on inherited
lines remain. Current source/PDB and deployed dependency checks match. All three
shader entry points compile without diagnostics. These checks qualify source and
headless behavior, not native rendering or original-game pixel parity. Compact
logs remain in `Multitool.Shared/TestOutput/quality-20261116`; no new payload
collection accompanies this result.

AF01's first word is a material identifier, **not a version**. Its complete
header, both serialized slots, texture declarations and disabled animation
parameters are retained. The ordinary skin bridge chooses slot zero; storage of
slot one does not create another draw. Admission requires the proved program,
matching ordinary/pass texture identity, no active texture animation or unknown
alpha program, and independently decoded raw GS pixels. Duplicate dictionary
names and competing full-name/stem aliases refuse instead of selecting one.

Fresh-file AF02 reading retains the complete version-six payload and authored
triangles. The incoming mask belongs to a later part-replacement operation and
does not select an outfit or remove triangles during standalone opening. Complete
stored frame channels remain inactive after the original clump binding; an
explicitly selected SKA supplies only its own admitted tracks. Known atomic
effect declarations must equal their disabled constructor defaults. Unknown,
duplicate and malformed declarations continue to refuse. The final known clump
extension may use its complete own extent after the declared atomic count, as
the original reader does; physical EOF, plugin extents and a unique final
extension remain mandatory. Other parent overruns are not repaired.

The selected program draws authored BinMesh strip/list order, including parity
advancement through degenerate connectors. Every nondegenerate occurrence still
matches the geometry's material and original vertex identities; the stream owns
winding where compatibility triangle winding differs. Ordinary admission keeps
its existing oriented matcher. Source indices must fit the original sixteen-bit
consumer. The exact source coordinate root is represented once on the skin root;
arbitrary transforms, mixed roots, malformed parents and cycles remain refused.

The specialized typed library `0x310` fresh-file route additionally accepts the
observed HAnim bit `0x08`, without assigning it an unproved semantic name. Both
original skater skins retain the same 29 ordered records with flags `8/9/A/B`;
their low two bits supply the existing parent traversal. The retained Idle
palette oracle covers all 348 semantic matrix floats with unchanged numeric
limits. General DFF admission still permits only `0x03`, and unknown bits such
as `0x04` or `0x10` refuse even in the specialized route. No flags, identities,
inverse binds, local matrices or animation keys are rewritten by this allowance;
complete material qualification is still required before scene publication.

The raw texture transport preserves GS byte values and zero alpha. RGB5 expands
by a left shift of three; the original TEXA defaults map the alpha bit to 0/128.
Only level-zero MXL=0, matching non-mip nearest/linear min/mag, repeat/clamp and
RGBA modulation are admitted. K/L source words remain retained, not guessed;
they cannot select another level or filter in this bounded profile. The shader
uses explicit viewer illumination, then original vertex-stage material
quantization, manual four-bit separable integer texture filtering, and
texture/modulation division by128. Visible and inspection paths share strict
alpha-greater-than-zero coverage. It is display-encoded opaque output, not PBR.

The filter arithmetic was checked against primary PCSX2 v2.9.94
[scanline filtering](https://github.com/PCSX2/pcsx2/blob/v2.9.94/pcsx2/GS/Renderers/SW/GSDrawScanline.cpp)
and [four-bit interpolation](https://github.com/PCSX2/pcsx2/blob/v2.9.94/pcsx2/GS/GSVector4i.h).
The implementation uses direct mathematical weighted sums, not copied emulator
code. [TEXA's register fields](https://github.com/PCSX2/pcsx2/blob/v2.9.94/pcsx2/GS/GSRegs.h)
were compared with the original initializer's literal. Original caller addresses
and bounded source observations remain in the existing binding notes. These
facts do not establish GS raster/interpolation/depth precision, original world
lighting or VU skinning parity on a desktop GPU.

| Callable group | Source-derived cost and lifetime |
| --- | --- |
| Plugin observation / AF01 / AF02 / fresh metadata | Linear in examined source bytes; counted arrays allocate only after physical bounds. AF02 owns payload and word copies. Frame catalogs remain owned parsed data. No external I/O. |
| Companion preparation | One existing companion read, legacy decode plus separate raw decode. Raw dictionary has a256MiB decoded cap and4096² image limit. No source lease escapes; cancellation/refusal publishes no partial raw dictionary. |
| Material admission / topology | Expected linear dictionary/occurrence lookup; O(materials + original triangles + stream indices) scratch. Triangle queues preserve multiplicity. Source checks cancel within traversal. |
| Scene preparation | O(vertices + influences + joints + clips + used pixels), plus PNG encoding; independent scene/pixel ownership. One image per distinct used raster. Pixel loops cancel, with checks surrounding the synchronous PNG encoder. |
| Native program | Sixteen pipeline variants created once on the owning graphics thread. Per draw constant state plus indexed geometry; nearest reads one texel, linear reads four. Shared owns posed data/images/submission; the route retains pipeline owners for retry if retirement fails. |
