// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Inspection;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The Details panel of a node: name, the in-game name a disc gives a level file, path, kind, media, size and,
///     for a listed level, how many items it holds; for an archive that did not open, why
///     (<see cref="BrowseNavigation.ReportsFailure" />).
/// </summary>
internal static class FilesDetailsDocument
{
    private static readonly object Provider = new();

    /// <summary>Every catalog key this class uses, for the catalog test.</summary>
    public static IReadOnlyList<string> Keys { get; } =
    [
        "Files.Details.Name", "Files.Details.Path", "Files.Details.Kind", "Files.Details.Media", "Files.Details.Size",
        "Files.Details.Items", "Files.Status.Count", "Files.Details.Failure", "Files.Details.Level"
    ];

    /// <summary>Describes one node of the shown tree.</summary>
    /// <param name="node">The selected node or the shown level.</param>
    /// <param name="sourceIdentity">The source the tree was listed from.</param>
    /// <param name="generation">The source generation, which rejects a document of a replaced source.</param>
    /// <returns>An immutable document for Shared's details view.</returns>
    /// <exception cref="ArgumentNullException">The node or source identity is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The generation is negative.</exception>
    public static StructuredDocument Create(BrowseNode node, object sourceIdentity, long generation)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        var facts = new List<DocumentProperty>
        {
            Fact("Files.Details.Name", DocumentText.Raw(node.Name)),
            Fact("Files.Details.Path", DocumentText.Raw(PathOf(node))),
            Fact("Files.Details.Kind", FilesDisplayText.Kind(node.Kind))
        };
        if (node.LevelName is { } level)
        {
            facts.Insert(1, Fact("Files.Details.Level", DocumentText.Raw(level)));
        }

        if (FilesDisplayText.Media(node.Media) is { } media)
        {
            facts.Add(Fact("Files.Details.Media", media));
        }

        if (FilesDisplayText.Size(node.Size) is { } size)
        {
            facts.Add(Fact("Files.Details.Size", size));
        }

        if (node.IsEnterable && node.ChildState == BrowseChildState.Loaded)
        {
            facts.Add(Fact("Files.Details.Items", DocumentText.Resource("Files.Status.Count", node.Children.Count)));
        }

        if (BrowseNavigation.ReportsFailure(node) && node.FailureReason is { } reason)
        {
            facts.Add(Fact("Files.Details.Failure", reason));
        }

        var domain = new InspectionDomain(sourceIdentity, generation, node, Provider, new object(), 0);
        return new StructuredDocument(domain, DocumentText.Raw(node.DisplayName), facts: facts);
    }

    /// <summary>The node's path from the source, root name first, "/" between levels.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>For example "TestData/Psx/Ps1/bits.psx".</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static string PathOf(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var names = new List<string>();
        for (BrowseNode? current = node; current is not null; current = current.Parent)
        {
            names.Add(current.Name);
        }

        names.Reverse();
        return string.Join('/', names);
    }

    /// <summary>One labelled fact.</summary>
    /// <param name="labelKey">The label's catalog key.</param>
    /// <param name="value">The value.</param>
    /// <returns>The property row.</returns>
    private static DocumentProperty Fact(string labelKey, DocumentText value) =>
        new(DocumentText.Resource(labelKey), value);
}
