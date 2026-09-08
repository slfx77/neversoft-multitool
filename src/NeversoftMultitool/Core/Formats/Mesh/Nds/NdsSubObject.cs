namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Vicarious Visions DS geometry file — the model format behind the three Tony
///     Hawk DS carts. The ARM9 loader names it <c>.\%08x.%08x.geometry.bin</c>
///     (Sk8land <c>FUN_02046440</c> composing through <c>FUN_020464ac</c>), so it
///     has no magic and no filename to key on and must be recognised structurally.
///     Layout: an 84-byte header of 21 little-endian u32s, then a prologue, then a
///     packed Nintendo GX display list.
///     <code>
///     [ 0] version = 4
///     [ 1] bounding-box X extent   (20.12)
///     [ 5] bounding-box Y extent   (20.12)
///     [ 9] bounding-box Z extent   (20.12)
///     [10..12] bounding-box CENTRE XYZ  (20.12)
///     [14] joint count             (the ARM9 model ctor reads +0x38 and sizes its
///                                   joint arrays from it: count*0x28 + 2*count*0x10)
///     [15] 84 -- joint offset table position, constant in every shipped file
///     [16] sub-object count
///     [17] offset of the sub-object offset table
///     [18] offset of the POLYGON_ATTR cull-patch section (also the record end)
///     [19] prologue size + 8; the display list begins at 76 + this
///     [20] display-list byte length -- the runtime's DMA count for the whole list
///     </code>
///     The display list runs from <c>76 + w19</c> to the first sub-object offset
///     (or to <c>w18</c> when there are no sub-objects) and consumes that span
///     EXACTLY — for 4,741 of 4,741 files across all three carts. Deriving the
///     start from the counts instead (<c>84 + joints*12 + subObjects*4</c>) is only
///     93% right, because joint records are not a fixed 12 bytes in every file.
///     The draw routine (Sk8land ITCM <c>0x01FFBBF0</c>) confirms both stored
///     fields: it DMAs <c>w20</c> bytes from <c>geom + 0x4C + w19</c> straight into
///     the GX FIFO.
///     The header's bounding box is an unusually good self-check: a decoder with a
///     wrong vertex format, fixed-point scale or matrix convention will not
///     reproduce it. Among rigid, self-contained models it matches to within 2% for
///     731/808 Sk8land, 793/808 Downhill Jam and 944/973 Proving Ground files; see
///     NdsGeometryTests for which classes are excluded and why. Words 10..12 are the
///     box CENTRE — see <see cref="NdsGeometryFile.DeclaredCentre" />, which corrects an earlier
///     "minimum corner" reading that was invisible because only the extents were
///     ever checked — so the oracle constrains WHERE the model sits as well as how
///     big it is, and a missing or misapplied outer transform fails it.
/// </summary>
/// <summary>
///     One sub-object: a texture, named by ordinal in the model's bank, plus the
///     TEXIMAGE_PARAM sites in the display list that the runtime patches with it.
/// </summary>
public sealed record NdsSubObject(int TextureIndex, int[] PatchSites);
