using System.Globalization;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats;

/// <summary>Qualifies captured archive entries by their original root-to-leaf table occurrences.</summary>
/// <param name="index">The immutable original-entry index for this filesystem.</param>
/// <param name="parent">The retained containing archive, or null for the root.</param>
/// <param name="parentOrdinal">The original table slot that opened this child, ignored for the root.</param>
/// <remarks>Nested references identify retained presentation inputs; the root source's stream API remains root-only.</remarks>
internal sealed class ExploreArchiveOccurrence(
    ExploreArchiveEntryIndex index, ExploreArchiveOccurrence? parent = null, int parentOrdinal = -1)
{
    /// <summary>The original entry objects, names and ordinals captured for this filesystem.</summary>
    internal ExploreArchiveEntryIndex Index { get; } = index;

    /// <summary>The containing occurrence, independent of the filesystem's potentially duplicated display path.</summary>
    private ExploreArchiveOccurrence? Parent { get; } = parent;

    /// <summary>The original entry slot in <see cref="Parent"/> that supplied this child.</summary>
    private int ParentOrdinal { get; } = parentOrdinal;

    /// <summary>Validates the leaf and every ancestor name before deriving a source-qualified identity.</summary>
    /// <param name="entry">The exact original leaf entry object, not an equivalent name or copied metadata.</param>
    /// <returns>The unchanged root reference or an ancestry-qualified nested presentation reference.</returns>
    /// <exception cref="ArgumentException">The entry is foreign or occupies several captured slots.</exception>
    /// <exception cref="InvalidOperationException">A captured leaf or ancestor name has changed.</exception>
    internal AssetReference GetReference(ArchiveEntry entry)
    {
        var ordinal = Index.GetOrdinal(entry);
        var leaf = Index.GetReference(ordinal);
        if (Parent is null)
        {
            return leaf;
        }

        var chain = new Stack<(AssetReference Reference, int Ordinal)>();
        chain.Push((leaf, ordinal));
        for (var current = this; current.Parent is { } ancestor; current = ancestor)
        {
            chain.Push((ancestor.Index.GetReference(current.ParentOrdinal), current.ParentOrdinal));
        }
        return new AssetReference(leaf.SourceId,
            string.Join('/', chain.Select(static item => item.Reference.Path)),
            "nmt-nested-archive-entry-v1:" + string.Join('/', chain.Select(static item =>
                item.Ordinal.ToString("x8", CultureInfo.InvariantCulture))));
    }
}
