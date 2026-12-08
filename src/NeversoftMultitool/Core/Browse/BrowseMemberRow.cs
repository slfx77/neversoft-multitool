// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Browse;

/// <summary>One member a provider lists inside a container file.</summary>
/// <param name="Name">The member's display name, one path segment; "/" and "\" are replaced in its path.</param>
/// <param name="Media">What the member is: a texture, a sound.</param>
/// <param name="Item">The provider's own row for the member, kept on the node for its preview and thumbnail code.</param>
/// <param name="Size">The member's byte length when the container records one, else null.</param>
internal sealed record BrowseMemberRow(string Name, BrowseMedia Media, object Item, long? Size = null);

/// <summary>What a provider gets to list one container.</summary>
/// <param name="Container">The container file's node.</param>
/// <param name="Source">The container's bytes: the loose file, or its entry of an entered archive.</param>
/// <param name="Lifetime">
///     A new lifetime over the tree's source, still scanning: the provider registers what its members keep open
///     here (<see cref="ExploreSourceLifetime.RegisterResource" />). The root archive's own lifetime completed its
///     scan long before and accepts nothing.
/// </param>
internal sealed record BrowseMemberRequest(BrowseNode Container, AssetSource Source, ExploreSourceLifetime Lifetime);
