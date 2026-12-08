// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The writer call of a PS1 parse that emitted a node range.</summary>
internal enum PsxNodePass
{
    /// <summary>The selected file itself: a level's <c>_g</c> geometry or a model's own objects.</summary>
    Geometry,

    /// <summary>The level's <c>_o</c> object bank at its authored and trigger placements.</summary>
    ObjectBank,

    /// <summary>Background objects from another environment's bank, chosen by the level's start commands.</summary>
    AlternateSky,

    /// <summary>The shared <c>items.psx</c> bank at POWERUP and substituted bank placements.</summary>
    Items,

    /// <summary>A placed traffic super at a BADDY node.</summary>
    Traffic
}

/// <summary>What a node range draws.</summary>
internal enum PsxNodeRangeKind
{
    /// <summary>An ordinary object or item.</summary>
    Object,

    /// <summary>A registered background layer.</summary>
    Sky,

    /// <summary>An object of loader-invisible faces that the engine forces to draw blended at its entity nodes.</summary>
    Ghost,

    /// <summary>A skinned traffic instance.</summary>
    Traffic
}

/// <summary>
///     The nodes <c>[FirstNode, EndNode)</c> one writer call emitted for one object placement. No verdict is stored:
///     what may be drawn is decided where the document is adapted, with the caller's own state.
/// </summary>
/// <param name="Pass">The writer call that emitted the range.</param>
/// <param name="Kind">What the range draws.</param>
/// <param name="File">The PS1 file whose meshes and faces the nodes were written from.</param>
/// <param name="FileName">
///     The name the game loads <paramref name="File" /> under (<c>skhan_o.psx</c>, <c>items.psx</c>), or null when the
///     writer call was given none.
/// </param>
/// <param name="ObjectIndex">The object in <paramref name="File" />, or null for a traffic super's whole file.</param>
/// <param name="MeshIndex">The object's mesh in <paramref name="File" />, or null for a traffic super's whole file.</param>
/// <param name="TriggerNodeIndex">The TRG node that placed it, or null for an unplaced object.</param>
/// <param name="FirstNode">The first document node of the range.</param>
/// <param name="EndNode">One past the last document node of the range.</param>
internal sealed record PsxNodeRange(
    PsxNodePass Pass,
    PsxNodeRangeKind Kind,
    PsxMeshFile File,
    string? FileName,
    int? ObjectIndex,
    int? MeshIndex,
    int? TriggerNodeIndex,
    int FirstNode,
    int EndNode)
{
    /// <summary>The mesh indices of <see cref="File" /> the range draws from.</summary>
    internal IEnumerable<int> SourceMeshIndices =>
        MeshIndex is { } mesh ? [mesh] : Enumerable.Range(0, File.Meshes.Count);

    /// <summary>Whether the document node lies in this range.</summary>
    internal bool Contains(int node) => node >= FirstNode && node < EndNode;
}

/// <summary>
///     Records which writer call, object and placement emitted each node of a PS1 document, in emission order. The
///     writer context and the document share one instance; a rolled-back layer truncates it with the document.
/// </summary>
internal sealed class PsxNodeMembership
{
    private readonly List<PsxNodeRange> _ranges = [];

    /// <summary>The recorded ranges, in emission order; they never overlap.</summary>
    internal IReadOnlyList<PsxNodeRange> Ranges => _ranges;

    /// <summary>The number of recorded ranges, for a rollback point.</summary>
    internal int Count => _ranges.Count;

    /// <summary>Adds the nodes one writer call emitted for one placement; an empty range is not recorded.</summary>
    /// <param name="range">The range, which must start at or after the end of the last one.</param>
    /// <exception cref="ArgumentException">The range is reversed or overlaps an earlier range.</exception>
    internal void Add(PsxNodeRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (range.EndNode < range.FirstNode || range.FirstNode < 0)
        {
            throw new ArgumentException("A node range must not be reversed or negative.", nameof(range));
        }
        if (_ranges.Count != 0 && range.FirstNode < _ranges[^1].EndNode)
        {
            throw new ArgumentException("Node ranges are recorded in emission order and never overlap.", nameof(range));
        }
        if (range.EndNode > range.FirstNode)
        {
            _ranges.Add(range);
        }
    }

    /// <summary>Drops every range recorded after a rollback point.</summary>
    /// <param name="count">The <see cref="Count" /> taken at the rollback point.</param>
    internal void Truncate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count < _ranges.Count)
        {
            _ranges.RemoveRange(count, _ranges.Count - count);
        }
    }

    /// <summary>Finds the range that holds a document node.</summary>
    /// <param name="node">The document node index.</param>
    /// <returns>The range, or null for a node no PS1 writer call recorded.</returns>
    internal PsxNodeRange? Find(int node)
    {
        var low = 0;
        var high = _ranges.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var range = _ranges[middle];
            if (node < range.FirstNode)
            {
                high = middle - 1;
            }
            else if (node >= range.EndNode)
            {
                low = middle + 1;
            }
            else
            {
                return range;
            }
        }
        return null;
    }
}
