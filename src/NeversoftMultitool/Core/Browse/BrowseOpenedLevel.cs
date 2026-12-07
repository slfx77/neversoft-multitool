// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Browse;

/// <summary>An archive node opened on a worker, waiting to be adopted where the tree is read; or why it is not listed.</summary>
/// <param name="NewScope">The scope opened for a root archive, which the tree already owns; null for a nested archive.</param>
/// <param name="Children">The archive node's children in display order, for <see cref="BrowseNode.AdoptOrderedChildren" />.</param>
/// <param name="Paths">Each new node's path from the source root.</param>
/// <param name="Declined">
///     Why an archive this tool reads elsewhere is not listed in Files, such as a disc image; null when it is listed.
/// </param>
internal sealed record BrowseOpenedLevel(
    ArchiveScope? NewScope,
    BrowseNode[] Children,
    IReadOnlyList<KeyValuePair<string, BrowseNode>> Paths,
    DocumentText? Declined = null)
{
    /// <summary>An archive that is not listed in Files, with the reason; the node keeps its kind.</summary>
    /// <param name="reason">The catalog expression that says why.</param>
    /// <returns>A level without children, scope or paths.</returns>
    /// <exception cref="ArgumentNullException">The reason is null.</exception>
    public static BrowseOpenedLevel NotListed(DocumentText reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new BrowseOpenedLevel(null, [], [], reason);
    }
}
