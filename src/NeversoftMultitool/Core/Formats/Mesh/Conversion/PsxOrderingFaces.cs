// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The engine list a node range's items are submitted in; a later list is drawn first within an entry.</summary>
internal enum PsxOrderingList
{
    /// <summary>The environment: the level geometry's item chain, submitted first.</summary>
    Environment,

    /// <summary>Objects of the level's object bank and the entities placed from it.</summary>
    Objects,

    /// <summary>Pickups and substituted bank objects drawn from items.psx.</summary>
    Items,

    /// <summary>The background layers, submitted last, every face at depth 0x7FFF.</summary>
    Sky
}

/// <summary>
///     The ordering-table inputs of every face one PS1 primitive draws: which face each triangle belongs to, and for
///     each face its raw ordinal, the four corners the engine takes its depth from and its bias.
/// </summary>
/// <remarks>
///     <para>
///         A face's depth is the largest IR3 of <see cref="Corners" /> (<see cref="PsxOrderingTable.Depth" /> of the view
///         depth times the level file's translation divisor), its entry <see cref="PsxOrderingTable.Entry" /> with its
///         bias. A triangle repeats its third corner as the fourth, as the loader copies the index. The corners are
///         the authored positions in the primitive's own vertex space, before the semi-transparent lift, so the
///         primitive's node transform places them; a face split into its own node keeps them relative to that node.
///         The sky's faces take <see cref="PsxOrderingTable.BackgroundDepth" /> instead.
///     </para>
///     <para>
///         The submission key is the list (<see cref="ListOf" />), the object ordinal
///         (<see cref="PsxNodeRange.ObjectIndex" />) and <see cref="RawFaces" />, all from the node's range. Within an
///         entry a later list, a later object and a later face are drawn first.
///     </para>
/// </remarks>
/// <param name="TriangleFaces">For each triangle of the primitive, the face it draws (an index into the arrays below).</param>
/// <param name="RawFaces">
///     Each face's ordinal in its mesh as the disc stores it, invisible and rejected faces counted
///     (<see cref="PsxParkOrderingFace.GetRawFaceIndices" />); both triangles of a quad share it.
/// </param>
/// <param name="Corners">Four corners of each face as x, y, z, twelve values per face.</param>
/// <param name="Biases">
///     Each face's bias as the face and its item decide it; <see cref="PsxOrderingFaceTable.Resolve" /> gives the
///     level's global where the face takes one.
/// </param>
/// <param name="DepthNotRead">
///     Why the corners are not the depth the engine stores, or null when they are: BlockVertices' depth for a sprite
///     corner was not read.
/// </param>
internal sealed record PsxOrderingFaces(
    int[] TriangleFaces,
    int[] RawFaces,
    float[] Corners,
    PsxFaceBias[] Biases,
    string? DepthNotRead)
{
    /// <summary>The values <see cref="Corners" /> holds per face.</summary>
    internal const int CornerValues = 12;

    /// <summary>The list a node range's items are submitted in.</summary>
    /// <param name="range">The range from <see cref="PsxNativeSource.NodeMembership" />.</param>
    /// <returns>The list: sky layers last, then items, objects and the environment first.</returns>
    /// <remarks>
    ///     The order among placed objects of one list (creation order at the trigger nodes) was not read; the object
    ///     ordinal stands for it, as in the park preview.
    /// </remarks>
    internal static PsxOrderingList ListOf(PsxNodeRange range) => range switch
    {
        { Kind: PsxNodeRangeKind.Sky } => PsxOrderingList.Sky,
        { Pass: PsxNodePass.Geometry } => PsxOrderingList.Environment,
        { Pass: PsxNodePass.Items } => PsxOrderingList.Items,
        _ => PsxOrderingList.Objects
    };
}
