// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Carries a PS1 document's member groups into the native scene as Shared layer sets, so a running view can show
///     and hide them without a new parse. A group that lists no member nodes is still a parse option: the emitted
///     geometry already holds its selected state, and it becomes no set.
/// </summary>
/// <remarks>
///     Node indices carry over unchanged, because the PS1 scene copy keeps every document node at its own index and
///     appends skeleton joints after them. Which nodes a set shows follows <see cref="ModelVisibilityMembership" />:
///     a node in several sets is shown when any of them is on, so content several groups share is listed by their
///     cell, whose state the tabs compute as the AND of theirs.
/// </remarks>
internal static class PsxSceneLayerSets
{
    /// <summary>The prefix of every set's source kind; the static PS1 route admits no other sets.</summary>
    internal const string SourceKindPrefix = "neversoft.psx.";

    /// <summary>Creates one set per group that lists its member nodes, in the document's group order.</summary>
    /// <param name="document">The parsed PS1 document.</param>
    /// <param name="token">Cancels between groups and member copies.</param>
    /// <returns>The sets, empty for a document whose groups are all parse options.</returns>
    internal static IReadOnlyList<SceneLayerSet> Create(ModelDocument document, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sets = new List<SceneLayerSet>();
        foreach (var group in document.VisibilityGroups)
        {
            token.ThrowIfCancellationRequested();
            if (group.MemberNodeIndices is not { } members)
            {
                continue;
            }
            sets.Add(new SceneLayerSet(group.Id, group.Label, members, group.DefaultEnabled,
                SourceKindPrefix + group.Source, group.ExclusiveSetId, cancellationToken: token));
        }
        return sets;
    }

    /// <summary>
    ///     Returns whether a group is a parse option: it lists no member nodes and no other group depends on it as a
    ///     parent or as one of a cell's groups.
    /// </summary>
    /// <param name="document">The parsed PS1 document.</param>
    /// <returns>True when at least one group is a parse option.</returns>
    internal static bool HasParseOptionGroups(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in document.VisibilityGroups)
        {
            if (group.ParentGroupId is { } parent)
            {
                named.Add(parent);
            }
            foreach (var cellGroup in group.CellGroupIds ?? [])
            {
                named.Add(cellGroup);
            }
        }
        return document.VisibilityGroups.Exists(group => group.MemberNodeIndices is null && !named.Contains(group.Id));
    }

    /// <summary>Returns whether a scene's layer set came from a PS1 document.</summary>
    /// <param name="set">The set to check.</param>
    /// <returns>True for a set whose source kind carries <see cref="SourceKindPrefix" />.</returns>
    internal static bool IsPsxSet(SceneLayerSet set) =>
        set.SourceKind.StartsWith(SourceKindPrefix, StringComparison.Ordinal);
}
