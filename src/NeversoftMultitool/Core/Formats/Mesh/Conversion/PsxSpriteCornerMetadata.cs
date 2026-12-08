// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Says what each emitted vertex of a PS1 v3 or v4 sprite primitive is expanded from, so the native packet route
///     can expand the corners per frame as the game does.
/// </summary>
/// <remarks>
///     <para>
///         The primitive's positions stay the head-on bake of <see cref="PsxSpriteVertexResolver" />, which the glTF,
///         Blender and web outputs draw. This record changes none of them: the glTF exporter does not read it and the
///         Blender package writer leaves it out of its manifest. Only <see cref="PsxSpriteCornerStreams" /> reads it.
///     </para>
///     <para>
///         The sources are the authored anchor and mate. A semi-transparent face's lift moves the baked positions
///         only, because the game draws a corner at its anchor's depth.
///     </para>
///     <para>
///         A document can hold the meshes of several files, and native admission reads the object records of the
///         first file only. The writer therefore says here, from the primitive's own file, whether the item that
///         draws it is one whose corners the game expands.
///     </para>
/// </remarks>
/// <param name="Corners">
///     One entry per emitted vertex, in vertex order; null for a vertex that is an ordinary position and not a corner.
/// </param>
/// <param name="ItemRefusal">
///     Why the game's expansion is not established for the item that draws this primitive (the corner arrangement of
///     its mesh, its angles or its flag 0x200; see <see cref="PsxSpriteCornerAdmission.ItemReason" />), or null when
///     it is established.
/// </param>
internal sealed record PsxSpriteCornerMetadata(
    IReadOnlyList<PsxSpriteCornerSource?> Corners,
    string? ItemRefusal = null)
    : NativeRenderMetadata("psx_sprite_corners");
