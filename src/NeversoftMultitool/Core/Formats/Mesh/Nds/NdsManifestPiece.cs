namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>One piece of a model set, as the game's own code declares it.</summary>
/// <param name="IdB">The geometry file's second id.</param>
/// <param name="TextureBankId">
///     The set whose <c>textureinfo</c> bank this piece draws with, or 0 for none.
///     Equal to the owning idA wherever it is non-zero (0 of 3,032 records name a
///     foreign set), so what it adds over the shipped spelling-based binding is the
///     ZERO case: 529 records across the three carts declare no bank at all, which
///     the GX-state join cannot say and can only guess at.
/// </param>
/// <param name="AnimationId">
///     The set whose <c>.\&lt;id&gt;.animation.bin</c> clip drives this piece, or 0.
///     Downhill Jam and Proving Ground name their clips this way; Sk8land instead
///     spells indexed clips per piece and leaves this word as a runtime cache slot,
///     null on disc — so the field is only reported when the file it names exists.
/// </param>
/// <param name="VisibilityMask">
///     The 64-bit potentially-visible set: bit <i>i</i> means "drawn while the camera
///     is in sector <i>i</i>", the sectors being the boxes in the set's <c>pvs</c>
///     file. All ones where a set ships no <c>pvs</c>.
/// </param>
/// <param name="ClassFlags">The record's class word; see <see cref="IsCamera" />.</param>
/// <param name="Name">The exporter's own object name, when the overlay carries it.</param>
public sealed record NdsManifestPiece(
    uint IdB,
    uint TextureBankId,
    uint AnimationId,
    ulong VisibilityMask,
    uint ClassFlags,
    string? Name)
{
    /// <summary>
    ///     Class 3 marks a piece that is never drawn. Every such record declares no
    ///     texture bank (529/529 and no others), its geometry issues no POLYGON_ATTR
    ///     at all, and where the overlay carries names they are all <c>Camera_*</c> /
    ///     <c>Cam_*</c> / <c>menu_*</c> — the same population
    ///     <see cref="NdsGeometryFile.IsCameraRig" /> finds from the file side.
    /// </summary>
    public bool IsCamera => ClassFlags == 3;
}
